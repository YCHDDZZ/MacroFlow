using System.Diagnostics;
using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Models;

namespace MacroFlow.Core.Scheduling;

/// <summary>调度器对外快照（不可变，可安全跨线程读取）。</summary>
public sealed record SchedulerSnapshot(
    SchedulerState State,
    string StatusText,
    string? CurrentBatchName,
    string? CurrentMacroName,
    int CurrentItemNumber,
    int CurrentItemTotal,
    DateTimeOffset? CooldownEndsAt,
    DateTimeOffset? StandbyUntil,
    string? NextBatchName,
    DateTimeOffset? NextBatchAt,
    DateTimeOffset? GlobalStopAt,
    SchedulerPauseOrigin PausedFrom,
    DateTimeOffset? PausedAt)
{
    public bool IsActive => State is SchedulerState.Standby
        or SchedulerState.RunningMacro
        or SchedulerState.Cooldown
        or SchedulerState.Paused
        or SchedulerState.Stopping;
}

/// <summary>
/// 确定性多批次调度状态机。运行在独立后台任务中，绝不占用 UI 线程。
/// </summary>
public sealed class SchedulerEngine : IDisposable
{
    private readonly IInputPlayer _player;
    private readonly IExternalMacroLoader _loader;
    private readonly IClock _clock;
    private readonly IAppLogger _logger;
    private readonly object _gate = new();

    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _stopWatchdogCts;
    private CancellationTokenSource? _itemCts;
    private CancellationTokenSource? _cooldownWaitCts;
    private CancellationTokenSource? _waitCts;
    private Task? _runTask;
    private TaskCompletionSource<bool>? _resumeTcs;

    private SchedulerState _state = SchedulerState.Idle;
    private SchedulerPauseOrigin _pauseOrigin = SchedulerPauseOrigin.None;
    private DateTimeOffset? _pausedAt;
    private DateTimeOffset? _cooldownEndsAt;
    private DateTimeOffset? _standbyUntil;
    private DateTimeOffset? _nextBatchAt;
    private DateTimeOffset? _globalStopAt;
    private string? _currentBatchName;
    private string? _currentMacroName;
    private string? _nextBatchName;
    private int _currentItemNumber;
    private int _currentItemTotal;
    private string _statusText = "空闲";

    private bool _globalStopTriggered;
    private bool _skipItemRequested;
    private bool _skipCooldownRequested;
    private bool _skipWaitRequested;
    private bool _disposed;

    public SchedulerEngine(IInputPlayer player, IExternalMacroLoader loader, IClock clock, IAppLogger logger)
    {
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _loader = loader ?? throw new ArgumentNullException(nameof(loader));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public event EventHandler<SchedulerSnapshot>? SnapshotChanged;

    public event EventHandler<SchedulerState>? StateChanged;

    public SchedulerState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public bool IsActive => Snapshot.IsActive;

    public SchedulerSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return BuildSnapshotUnsafe();
            }
        }
    }

    /// <summary>按批次预定时间运行，直到全部完成、全局到点或被中止。</summary>
    public Task StartScheduleAsync(SchedulePlan plan)
    {
        return StartInternal(plan, runNow: false);
    }

    /// <summary>忽略所有预定时刻，按批次与队列顺序立即连续执行。</summary>
    public Task RunNowAsync(SchedulePlan plan)
    {
        return StartInternal(plan, runNow: true);
    }

    private Task StartInternal(SchedulePlan plan, bool runNow)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ThrowIfDisposed();

        lock (_gate)
        {
            if (_state is not (SchedulerState.Idle or SchedulerState.Completed or SchedulerState.Aborted))
            {
                throw new InvalidOperationException("调度器已在运行中，请先停止当前任务。");
            }

            _runCts?.Dispose();
            _runCts = new CancellationTokenSource();
            _stopWatchdogCts?.Dispose();
            _stopWatchdogCts = null;
            _resumeTcs = null;
            _pauseOrigin = SchedulerPauseOrigin.None;
            _pausedAt = null;
            _cooldownEndsAt = null;
            _standbyUntil = null;
            _nextBatchAt = null;
            _nextBatchName = null;
            _globalStopAt = null;
            _currentBatchName = null;
            _currentMacroName = null;
            _currentItemNumber = 0;
            _currentItemTotal = 0;
            _globalStopTriggered = false;
            _skipItemRequested = false;
            _skipCooldownRequested = false;
            _skipWaitRequested = false;
            _state = SchedulerState.Standby;
            _statusText = runNow ? "准备立即运行" : "准备待命";
        }

        foreach (var batch in plan.Batches)
        {
            batch.StatusText = batch.IsEnabled ? "等待" : "已禁用";
            batch.NextRunText = "—";
            foreach (var item in batch.Items)
            {
                item.Status = item.IsEnabled ? "待执行" : "已禁用";
                item.LastDurationMs = 0;
            }
        }

        _logger.Info(runNow
            ? $"立即运行：方案 [{plan.Name}]，{plan.EnabledBatchCount} 个启用批次，{plan.EnabledItemCount} 个启用项。"
            : $"启动定时待命：方案 [{plan.Name}]，{plan.EnabledBatchCount} 个启用批次，{plan.EnabledItemCount} 个启用项。");

        RaiseSnapshot();
        var token = _runCts.Token;

        _runTask = Task.Run(() => RunAsync(plan, runNow, token), CancellationToken.None);
        return _runTask;
    }

    public void Pause()
    {
        SchedulerPauseOrigin origin;
        bool cancelCooldownWait = false;

        lock (_gate)
        {
            if (_state is not (SchedulerState.Standby or SchedulerState.RunningMacro or SchedulerState.Cooldown))
            {
                return;
            }

            origin = _state switch
            {
                SchedulerState.RunningMacro => SchedulerPauseOrigin.RunningMacro,
                SchedulerState.Cooldown => SchedulerPauseOrigin.Cooldown,
                _ => SchedulerPauseOrigin.Standby
            };

            _pauseOrigin = origin;
            _pausedAt = _clock.Now;
            _resumeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _state = SchedulerState.Paused;
            _statusText = "已暂停";
            cancelCooldownWait = origin == SchedulerPauseOrigin.Cooldown;
        }

        if (origin == SchedulerPauseOrigin.RunningMacro)
        {
            _player.Pause();
        }

        if (cancelCooldownWait)
        {
            CancelQuietly(GetCooldownWaitTokenSource());
        }

        _logger.Warn($"调度已暂停（暂停前状态：{PauseOriginText(origin)}）。");
        RaiseStateChanged(SchedulerState.Paused);
        RaiseSnapshot();
    }

    public void Resume()
    {
        TaskCompletionSource<bool>? resumeTcs;
        SchedulerPauseOrigin origin;
        DateTimeOffset pausedAt;
        SchedulerState restored;

        lock (_gate)
        {
            if (_state != SchedulerState.Paused)
            {
                return;
            }

            origin = _pauseOrigin;
            pausedAt = _pausedAt ?? _clock.Now;
            resumeTcs = _resumeTcs;
            _resumeTcs = null;
            _pausedAt = null;
            _pauseOrigin = SchedulerPauseOrigin.None;
            restored = origin switch
            {
                SchedulerPauseOrigin.RunningMacro => SchedulerState.RunningMacro,
                SchedulerPauseOrigin.Cooldown => SchedulerState.Cooldown,
                _ => SchedulerState.Standby
            };
            _state = restored;
            _statusText = "已继续";
        }

        if (origin == SchedulerPauseOrigin.RunningMacro)
        {
            _player.Resume();
        }

        resumeTcs?.TrySetResult(true);
        var pausedDuration = _clock.Now - pausedAt;
        _logger.Info($"调度已继续（暂停 {pausedDuration.TotalSeconds:0.0} 秒）。");
        RaiseStateChanged(restored);
        RaiseSnapshot();
    }

    /// <summary>跳过当前项 / 当前冷却 / 当前待命批次。</summary>
    public void SkipCurrent()
    {
        CancellationTokenSource? target = null;
        SchedulerState state;
        string what;

        lock (_gate)
        {
            state = _state;
            switch (state)
            {
                case SchedulerState.RunningMacro:
                    _skipItemRequested = true;
                    target = _itemCts;
                    what = "当前宏";
                    break;
                case SchedulerState.Cooldown:
                    _skipCooldownRequested = true;
                    target = _cooldownWaitCts;
                    what = "当前冷却";
                    break;
                case SchedulerState.Standby:
                    _skipWaitRequested = true;
                    target = _waitCts;
                    what = "当前待命批次";
                    break;
                default:
                    return;
            }
        }

        CancelQuietly(target);
        _logger.Warn($"用户请求跳过{what}。");
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? task;

        lock (_gate)
        {
            if (_state is SchedulerState.Idle or SchedulerState.Completed or SchedulerState.Aborted)
            {
                return;
            }

            _state = SchedulerState.Stopping;
            _statusText = "正在停止…";
            cts = _runCts;
            task = _runTask;
        }

        RaiseStateChanged(SchedulerState.Stopping);
        RaiseSnapshot();
        _logger.Warn("正在停止调度…");
        CancelQuietly(cts);
        _player.ResetInputState();

        if (task is not null)
        {
            try
            {
                await task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _logger.Error("调度任务在 5 秒内未退出，已强制放弃等待。");
            }
            catch (OperationCanceledException)
            {
                // 正常停止路径。
            }
        }
    }

    private async Task RunAsync(SchedulePlan plan, bool runNow, CancellationToken ct)
    {
        try
        {
            _globalStopAt = ComputeGlobalStop(plan.GlobalStopTime, _clock.Now);
            if (_globalStopAt is { } stopAt)
            {
                _logger.Info($"全局到点停止已启用：{stopAt:yyyy-MM-dd HH:mm:ss}。");
                StartStopWatchdog(stopAt, ct);
            }
            else
            {
                _logger.Info("全局到点停止未启用。");
            }

            if (runNow)
            {
                await RunAllNowAsync(plan, ct).ConfigureAwait(false);
            }
            else
            {
                await RunScheduledAsync(plan, ct).ConfigureAwait(false);
            }

            if (_globalStopTriggered)
            {
                _logger.Warn("调度因到达全局停止时间而结束。");
            }
            else
            {
                _logger.Info("全部批次执行完成，调度结束。");
            }

            lock (_gate)
            {
                _state = SchedulerState.Completed;
                _statusText = "已完成";
            }

            RaiseStateChanged(SchedulerState.Completed);
            RaiseSnapshot();
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                _state = SchedulerState.Aborted;
                _statusText = _globalStopTriggered ? "已到点停止" : "已中止";
            }

            _logger.Warn(_globalStopTriggered ? "调度已按全局停止时间中止。" : "调度已被中止。");
            RaiseStateChanged(SchedulerState.Aborted);
            RaiseSnapshot();
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _state = SchedulerState.Aborted;
                _statusText = "异常中止";
            }

            _logger.Error("调度执行发生未处理异常，已安全中止。", ex);
            RaiseStateChanged(SchedulerState.Aborted);
            RaiseSnapshot();
        }
        finally
        {
            CleanupRun();
        }
    }

    private async Task RunScheduledAsync(SchedulePlan plan, CancellationToken ct)
    {
        var schedule = BatchScheduleCalculator.Calculate(plan, _clock.Now);
        if (schedule.Count == 0)
        {
            _logger.Warn("没有启用的批次，调度直接结束。");
            return;
        }

        _logger.Info($"时间链计算完成，共 {schedule.Count} 个批次：" +
            string.Join(" → ", schedule.Select(s => $"{s.Batch.Name}@{s.DueAt:MM-dd HH:mm:ss}")));

        for (var i = 0; i < schedule.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (CheckGlobalStopBeforeBatch())
            {
                throw new OperationCanceledException(ct);
            }

            var scheduled = schedule[i];
            var skipped = await WaitForDueAsync(scheduled, ct).ConfigureAwait(false);
            if (skipped)
            {
                continue;
            }

            if (CheckGlobalStopBeforeBatch())
            {
                throw new OperationCanceledException(ct);
            }

            if (BatchScheduleCalculator.IsExpired(scheduled.DueAt, _clock.Now))
            {
                if (plan.CatchUpPolicy == CatchUpPolicy.SkipExpired)
                {
                    scheduled.Batch.StatusText = "已跳过（过期）";
                    _logger.Warn(
                        $"[SKIP] 批次 [{scheduled.Batch.Name}] 预定 {scheduled.DueAt:yyyy-MM-dd HH:mm:ss}，" +
                        $"当前 {_clock.Now:HH:mm:ss} 已过期，按策略跳过。");
                    continue;
                }

                _logger.Warn(
                    $"批次 [{scheduled.Batch.Name}] 预定 {scheduled.DueAt:HH:mm:ss} 已过期，" +
                    $"按策略立即补跑（延迟 {(_clock.Now - scheduled.DueAt).TotalSeconds:0.0} 秒）。");
            }

            await ExecuteBatchAsync(plan, scheduled.Batch, ct).ConfigureAwait(false);
            scheduled.Batch.NextRunText = "已完成";

            if (i + 1 < schedule.Count)
            {
                lock (_gate)
                {
                    _nextBatchName = schedule[i + 1].Batch.Name;
                    _nextBatchAt = schedule[i + 1].DueAt;
                    _standbyUntil = schedule[i + 1].DueAt;
                    _currentBatchName = null;
                    _currentMacroName = null;
                    _currentItemNumber = 0;
                    _currentItemTotal = 0;
                    _state = SchedulerState.Standby;
                    _statusText = $"等待下一批次：{_nextBatchName}";
                }

                RaiseStateChanged(SchedulerState.Standby);
                RaiseSnapshot();
            }
        }
    }

    private async Task RunAllNowAsync(SchedulePlan plan, CancellationToken ct)
    {
        var batches = plan.Batches.Where(b => b.IsEnabled).ToList();
        if (batches.Count == 0)
        {
            _logger.Warn("没有启用的批次，立即运行无事可做。");
            return;
        }

        foreach (var batch in batches)
        {
            ct.ThrowIfCancellationRequested();
            if (CheckGlobalStopBeforeBatch())
            {
                throw new OperationCanceledException(ct);
            }

            await ExecuteBatchAsync(plan, batch, ct).ConfigureAwait(false);
            batch.NextRunText = "已执行";
        }
    }

    private async Task<bool> WaitForDueAsync(ScheduledBatch scheduled, CancellationToken ct)
    {
        var due = scheduled.DueAt;
        var now = _clock.Now;
        var batch = scheduled.Batch;

        if (due > now)
        {
            lock (_gate)
            {
                _nextBatchName = batch.Name;
                _nextBatchAt = due;
                _standbyUntil = due;
                _state = SchedulerState.Standby;
                _statusText = $"待命：{batch.Name} 将于 {due:MM-dd HH:mm:ss} 触发";
            }

            RaiseStateChanged(SchedulerState.Standby);
            RaiseSnapshot();
            _logger.Info($"待命：批次 [{batch.Name}] 预定 {due:yyyy-MM-dd HH:mm:ss}（剩余 {(due - now).TotalSeconds:0.0} 秒）。");

            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_gate)
            {
                _waitCts = waitCts;
            }

            try
            {
                await _clock.Delay(due - now, waitCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                if (_skipWaitRequested)
                {
                    lock (_gate)
                    {
                        _skipWaitRequested = false;
                    }

                    batch.StatusText = "已跳过（手动）";
                    _logger.Warn($"[SKIP] 已手动跳过待命中的批次 [{batch.Name}]。");
                    ClearStandby();
                    return true;
                }

                throw;
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_waitCts, waitCts))
                    {
                        _waitCts = null;
                    }
                }
            }

            ClearStandby();
        }
        else
        {
            _logger.Info($"批次 [{batch.Name}] 预定时刻已到，立即执行。");
        }

        if (_paused)
        {
            await WaitWhilePausedAsync(ct).ConfigureAwait(false);
        }

        return false;
    }

    private async Task ExecuteBatchAsync(SchedulePlan plan, BatchSlot batch, CancellationToken ct)
    {
        await WaitWhilePausedAsync(ct).ConfigureAwait(false);

        lock (_gate)
        {
            _currentBatchName = batch.Name;
            _currentMacroName = null;
            _nextBatchName = null;
            _nextBatchAt = null;
            _standbyUntil = null;
            _currentItemNumber = 0;
            _currentItemTotal = batch.Items.Count(i => i.IsEnabled);
        }

        batch.StatusText = "运行中";
        batch.NextRunText = "运行中";
        RaiseSnapshot();

        var items = batch.Items.Where(i => i.IsEnabled).ToList();
        var maxRounds = batch.RepeatPolicy switch
        {
            BatchRepeatPolicy.Once => 1,
            BatchRepeatPolicy.RepeatN => Math.Max(1, batch.RepeatCount),
            BatchRepeatPolicy.Loop => int.MaxValue,
            _ => 1
        };

        _logger.Info($"批次 [{batch.Name}] 开始：{items.Count} 个启用项，轮次策略 {batch.RepeatSummary}" +
            (batch.CooldownBetweenRounds > TimeSpan.Zero
                ? $"，轮间冷却 {BatchSlot.FormatDuration(batch.CooldownBetweenRounds)}"
                : string.Empty) + "。");

        if (items.Count == 0)
        {
            batch.StatusText = "空批次";
            _logger.Warn($"[SKIP] 批次 [{batch.Name}] 没有启用项，已跳过。");
            return;
        }

        if (batch.RepeatPolicy == BatchRepeatPolicy.Loop && plan.GlobalStopTime is null)
        {
            _logger.Warn($"批次 [{batch.Name}] 为无限循环且未设置全局停止时间，将持续运行直到手动停止。");
        }

        for (var round = 1; round <= maxRounds; round++)
        {
            ct.ThrowIfCancellationRequested();
            if (CheckGlobalStopBeforeBatch())
            {
                throw new OperationCanceledException(ct);
            }

            if (maxRounds > 1)
            {
                _logger.Info($"批次 [{batch.Name}] 第 {round} 轮开始。");
            }

            if (round == 1)
            {
                foreach (var disabled in batch.Items.Where(i => !i.IsEnabled))
                {
                    _logger.Info($"[SKIP] 批次 [{batch.Name}] 项 [{disabled.MacroName}] 已禁用，跳过。");
                }
            }

            var index = 0;
            foreach (var item in items)
            {
                index++;
                ct.ThrowIfCancellationRequested();
                await ExecuteItemAsync(plan, batch, item, index, items.Count, ct).ConfigureAwait(false);
            }

            _logger.Info($"批次 [{batch.Name}] 第 {round} 轮执行完毕。");

            if (round < maxRounds)
            {
                await CooldownAsync(
                    batch.CooldownBetweenRounds,
                    $"批次 [{batch.Name}] 轮间冷却",
                    ct).ConfigureAwait(false);
            }
        }

        batch.StatusText = "已完成";
        batch.NextRunText = "已完成";
        _logger.Info($"批次 [{batch.Name}] 完成。");

        lock (_gate)
        {
            _currentMacroName = null;
            _currentItemNumber = 0;
            _currentItemTotal = 0;
        }

        RaiseSnapshot();
    }

    private async Task ExecuteItemAsync(
        SchedulePlan plan,
        BatchSlot batch,
        QueueItem item,
        int index,
        int total,
        CancellationToken ct)
    {
        lock (_gate)
        {
            _currentItemNumber = index;
            _currentItemTotal = total;
            _currentMacroName = item.MacroName;
        }

        item.Status = "准备中";
        RaiseSnapshot();

        MacroRecording? macro;
        string sourceText;

        if (item.SourceKind == MacroSourceKind.ExternalFile)
        {
            sourceText = "外部文件";
            if (string.IsNullOrWhiteSpace(item.FilePath))
            {
                item.Status = "失效";
                _logger.Error($"[ERROR] 批次 [{batch.Name}] 项 [{item.MacroName}] 未指定外部文件路径，已跳过。");
                return;
            }

            try
            {
                macro = _loader.Load(item.FilePath);
            }
            catch (Exception ex)
            {
                item.Status = "失效";
                _logger.Error(
                    $"[ERROR] 批次 [{batch.Name}] 项 [{item.MacroName}] 加载外部文件失败：{item.FilePath}；" +
                    $"原因：{ex.Message}。已跳过该项并继续。",
                    ex);
                return;
            }
        }
        else
        {
            sourceText = "内存宏";
            macro = item.InlineMacro;
        }

        if (macro is null || macro.IsEmpty)
        {
            item.Status = "空宏";
            _logger.Error($"[ERROR] 批次 [{batch.Name}] 项 [{item.MacroName}] 宏内容为空，已跳过并继续下一项。");
            return;
        }

        var speed = item.SpeedOverride ?? plan.GlobalSpeed;
        var speedSource = item.SpeedOverride is null ? "继承全局" : "项内覆盖";
        var repeats = Math.Max(1, item.RepeatCount);

        for (var rep = 1; rep <= repeats; rep++)
        {
            ct.ThrowIfCancellationRequested();
            await WaitWhilePausedAsync(ct).ConfigureAwait(false);

            lock (_gate)
            {
                _state = SchedulerState.RunningMacro;
                _statusText = $"正在执行：{batch.Name} / {item.MacroName}（{rep}/{repeats}）";
            }

            RaiseStateChanged(SchedulerState.RunningMacro);
            RaiseSnapshot();

            item.Status = "运行中";
            _logger.Info(
                $"宏 [{item.MacroName}] 开始执行（第 {rep}/{repeats} 遍，倍速 {speed:0.##}x，{speedSource}，来源 {sourceText}）。");

            using var itemCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_gate)
            {
                _itemCts = itemCts;
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                await _player.PlayAsync(macro, new PlaybackOptions { Speed = speed }, itemCts.Token)
                    .ConfigureAwait(false);

                stopwatch.Stop();
                item.LastDurationMs = stopwatch.Elapsed.TotalMilliseconds;
                item.Status = "完成";

                _logger.Info(
                    $"宏 [{item.MacroName}] 第 {rep}/{repeats} 遍完成，用时 {stopwatch.Elapsed.TotalSeconds:0.00} 秒。");
            }
            catch (OperationCanceledException)
            {
                stopwatch.Stop();
                if (ct.IsCancellationRequested)
                {
                    item.Status = "已中止";
                    throw;
                }

                if (_skipItemRequested)
                {
                    lock (_gate)
                    {
                        _skipItemRequested = false;
                    }

                    item.Status = "已跳过";
                    _logger.Warn($"[SKIP] 已手动跳过宏 [{item.MacroName}]（第 {rep}/{repeats} 遍）。");
                    return;
                }

                item.Status = "已中止";
                throw;
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_itemCts, itemCts))
                    {
                        _itemCts = null;
                    }
                }

                _player.ResetInputState();
            }

            if (item.CooldownAfter > TimeSpan.Zero)
            {
                await CooldownAsync(
                    item.CooldownAfter,
                    $"宏 [{item.MacroName}] 后冷却",
                    ct).ConfigureAwait(false);
            }
        }
    }

    private async Task CooldownAsync(TimeSpan duration, string reason, CancellationToken ct)
    {
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        var end = _clock.Now + duration;
        lock (_gate)
        {
            _cooldownEndsAt = end;
            _state = SchedulerState.Cooldown;
            _statusText = $"冷却：{reason}";
        }

        RaiseStateChanged(SchedulerState.Cooldown);
        RaiseSnapshot();
        _logger.Info($"开始冷却：{reason}，时长 {BatchSlot.FormatDuration(duration)}，至 {end:HH:mm:ss}。");

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                if (_skipCooldownRequested)
                {
                    lock (_gate)
                    {
                        _skipCooldownRequested = false;
                        _cooldownEndsAt = null;
                    }

                    _logger.Warn($"[SKIP] 已手动跳过冷却：{reason}。");
                    RaiseSnapshot();
                    return;
                }

                if (_paused)
                {
                    var pauseStart = _pausedAt ?? _clock.Now;
                    await WaitWhilePausedAsync(ct).ConfigureAwait(false);
                    var pausedDuration = _clock.Now - pauseStart;
                    end += pausedDuration;

                    lock (_gate)
                    {
                        _cooldownEndsAt = end;
                    }

                    _logger.Info($"冷却在暂停期间顺延 {pausedDuration.TotalSeconds:0.0} 秒，新结束时刻 {end:HH:mm:ss}。");
                    RaiseSnapshot();
                    continue;
                }

                var remaining = end - _clock.Now;
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                lock (_gate)
                {
                    _cooldownWaitCts = waitCts;
                }

                // 暂停可能恰好发生在“检查 paused”与“注册等待”之间，这里补一次取消。
                if (_paused)
                {
                    CancelQuietly(waitCts);
                }

                try
                {
                    await _clock.Delay(remaining, waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested)
                    {
                        throw;
                    }

                    if (_skipCooldownRequested || _paused)
                    {
                        continue;
                    }

                    throw;
                }
                finally
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_cooldownWaitCts, waitCts))
                        {
                            _cooldownWaitCts = null;
                        }
                    }
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _cooldownEndsAt = null;
                _cooldownWaitCts = null;
            }
        }

        _logger.Info($"冷却结束：{reason}。");
        RaiseSnapshot();
    }

    private async Task WaitWhilePausedAsync(CancellationToken ct)
    {
        while (true)
        {
            Task? waitTask = null;
            lock (_gate)
            {
                if (!_paused)
                {
                    return;
                }

                waitTask = _resumeTcs?.Task;
            }

            if (waitTask is null)
            {
                return;
            }

            await waitTask.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private bool _paused
    {
        get
        {
            lock (_gate)
            {
                return _state == SchedulerState.Paused;
            }
        }
    }

    private bool CheckGlobalStopBeforeBatch()
    {
        lock (_gate)
        {
            if (!_globalStopTriggered)
            {
                return false;
            }
        }

        return true;
    }

    private void StartStopWatchdog(DateTimeOffset stopAt, CancellationToken runToken)
    {
        var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(runToken);
        lock (_gate)
        {
            _stopWatchdogCts = watchdogCts;
        }

        var token = watchdogCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var delay = stopAt - _clock.Now;
                if (delay > TimeSpan.Zero)
                {
                    await _clock.Delay(delay, token).ConfigureAwait(false);
                }

                token.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    _globalStopTriggered = true;
                    _statusText = "到达全局停止时间，正在停止";
                    _state = SchedulerState.Stopping;
                    _runCts?.Cancel();
                }

                _logger.Warn($"到达全局停止时间 {stopAt:yyyy-MM-dd HH:mm:ss}，正在停止所有任务。");
                RaiseStateChanged(SchedulerState.Stopping);
                RaiseSnapshot();
            }
            catch (OperationCanceledException)
            {
                // 正常运行结束时会取消看门狗。
            }
            catch (Exception ex)
            {
                _logger.Error("全局停止看门狗发生异常。", ex);
            }
        }, CancellationToken.None);
    }

    private void CleanupRun()
    {
        _player.ResetInputState();

        CancellationTokenSource? runCts;
        CancellationTokenSource? watchdogCts;
        lock (_gate)
        {
            runCts = _runCts;
            watchdogCts = _stopWatchdogCts;
            _runCts = null;
            _stopWatchdogCts = null;
            _itemCts = null;
            _cooldownWaitCts = null;
            _waitCts = null;
            _resumeTcs = null;
            _pauseOrigin = SchedulerPauseOrigin.None;
            _pausedAt = null;
            _cooldownEndsAt = null;
            _standbyUntil = null;
            _nextBatchAt = null;
            _nextBatchName = null;
            _globalStopAt = null;
            _currentBatchName = null;
            _currentMacroName = null;
            _currentItemNumber = 0;
            _currentItemTotal = 0;
            _skipItemRequested = false;
            _skipCooldownRequested = false;
            _skipWaitRequested = false;
            _state = SchedulerState.Idle;
            _statusText = "空闲";
        }

        CancelQuietly(watchdogCts);
        watchdogCts?.Dispose();
        runCts?.Dispose();
        _globalStopTriggered = false;

        _logger.Info("调度器已复位为空闲状态。");
        RaiseStateChanged(SchedulerState.Idle);
        RaiseSnapshot();
    }

    private DateTimeOffset? ComputeGlobalStop(TimeSpan? timeOfDay, DateTimeOffset now)
    {
        if (timeOfDay is null)
        {
            return null;
        }

        var time = timeOfDay.Value;
        if (time < TimeSpan.Zero || time >= TimeSpan.FromDays(1))
        {
            _logger.Warn($"全局停止时刻 {time} 不在 0:00:00–23:59:59 范围内，已忽略。");
            return null;
        }

        var candidate = new DateTimeOffset(now.Date.Add(time), now.Offset);
        if (candidate <= now)
        {
            candidate = candidate.AddDays(1);
        }

        return candidate;
    }

    private void ClearStandby()
    {
        lock (_gate)
        {
            _standbyUntil = null;
        }

        RaiseSnapshot();
    }

    private void RaiseSnapshot()
    {
        SchedulerSnapshot snapshot;
        lock (_gate)
        {
            snapshot = BuildSnapshotUnsafe();
        }

        try
        {
            SnapshotChanged?.Invoke(this, snapshot);
        }
        catch
        {
            // 订阅方异常不得影响调度线程。
        }
    }

    private void RaiseStateChanged(SchedulerState state)
    {
        try
        {
            StateChanged?.Invoke(this, state);
        }
        catch
        {
            // 订阅方异常不得影响调度线程。
        }
    }

    private SchedulerSnapshot BuildSnapshotUnsafe()
    {
        return new SchedulerSnapshot(
            _state,
            _statusText,
            _currentBatchName,
            _currentMacroName,
            _currentItemNumber,
            _currentItemTotal,
            _cooldownEndsAt,
            _standbyUntil,
            _nextBatchName,
            _nextBatchAt,
            _globalStopAt,
            _pauseOrigin,
            _pausedAt);
    }

    private CancellationTokenSource? GetCooldownWaitTokenSource()
    {
        lock (_gate)
        {
            return _cooldownWaitCts;
        }
    }

    private static string PauseOriginText(SchedulerPauseOrigin origin)
    {
        return origin switch
        {
            SchedulerPauseOrigin.RunningMacro => "回放中",
            SchedulerPauseOrigin.Cooldown => "冷却中",
            SchedulerPauseOrigin.Standby => "待命中",
            _ => "未知"
        };
    }

    private static void CancelQuietly(CancellationTokenSource? cts)
    {
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放则无需取消。
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(SchedulerEngine));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _runCts;
        }

        CancelQuietly(cts);
        _player.ResetInputState();
        cts?.Dispose();
    }
}
