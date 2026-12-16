using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MacroFlow.App.Services;
using MacroFlow.App.Views;
using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Models;
using MacroFlow.Core.Scheduling;
using MacroFlow.Core.Serialization;
using MacroFlow.Core.Services;
using Application = System.Windows.Application;

namespace MacroFlow.App.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly SchedulerEngine _engine;
    private readonly IInputRecorder _recorder;
    private readonly IExternalMacroLoader _macroLoader;
    private readonly IAppLogger _logger;
    private readonly IGlobalHotkeyService _hotkeys;
    private readonly PowerPolicyController _powerPolicy;
    private readonly PlanStateService _stateService;
    private readonly FileExportService _export;
    private readonly PlanFileService _planFiles;
    private readonly IDialogService _dialogs;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;

    private SchedulePlan _plan = SchedulePlan.CreateDefault();
    private bool _addRecordingToBatch;
    private bool _disposed;
    private bool _shuttingDown;
    private bool _planDirty;
    private bool _suppressDirty;
    private DateTimeOffset _lastPlanChange;
    private DateTimeOffset? _countdownTarget;
    private DateTimeOffset _countdownObservedAt;
    private double _countdownTotalSeconds;

    public MainViewModel(
        SchedulerEngine engine,
        IInputRecorder recorder,
        IExternalMacroLoader macroLoader,
        IAppLogger logger,
        IGlobalHotkeyService hotkeys,
        PowerPolicyController powerPolicy,
        PlanStateService stateService,
        FileExportService export,
        PlanFileService planFiles,
        IDialogService dialogs,
        LogViewModel log,
        RecorderViewModel recorderState,
        BatchSchedulerViewModel batches)
    {
        _engine = engine;
        _recorder = recorder;
        _macroLoader = macroLoader;
        _logger = logger;
        _hotkeys = hotkeys;
        _powerPolicy = powerPolicy;
        _stateService = stateService;
        _export = export;
        _planFiles = planFiles;
        _dialogs = dialogs;
        Log = log;
        Recorder = recorderState;
        BatchesVm = batches;

        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        _engine.SnapshotChanged += OnEngineSnapshotChanged;
        _hotkeys.StopRequested += OnHotkeyStopRequested;
        BatchesVm.PropertyChanged += OnBatchesPropertyChanged;
        BatchesVm.PlanChanged += OnPlanChanged;

        _stateService.TryLoad(out var loaded);
        SetPlan(loaded ?? SchedulePlan.CreateDefault());

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _timer.Tick += OnTimerTick;
        _timer.Start();

        _logger.Info("MacroFlow 已启动，单文件运行，全程不自动生成任何磁盘文件。");
    }

    public LogViewModel Log { get; }

    public RecorderViewModel Recorder { get; }

    public BatchSchedulerViewModel BatchesVm { get; }

    public SchedulePlan Plan => _plan;

    public ObservableCollection<BatchSlot> Batches => _plan.Batches;

    public ObservableCollection<MacroRecording> MacroLibrary => _plan.MacroLibrary;

    /// <summary>内存宏库多选集合，由列表控件同步选中项。</summary>
    public ObservableCollection<MacroRecording> SelectedLibraryMacros { get; } = new();

    public IReadOnlyList<string> SpeedPresets { get; } = new[] { "0.5", "1", "2", "4", "8" };

    public string RegistryStatusText => _plan.AutoRemember
        ? "自动记忆：开启 · HKCU\\Software\\MacroFlow"
        : "自动记忆：关闭 · 退出不写注册表";

    public string StopHotkeyDisplay => $"紧急停止  {_plan.StopHotkeyText} / Pause";

    public string GlobalStopSummary => _plan.GlobalStopTime is { } time
        ? $"每日 {BatchSlot.FormatTime(time)} 自动停止"
        : "未启用到点停止";

    [ObservableProperty]
    private QueueItem? _selectedItem;

    [ObservableProperty]
    private MacroRecording? _selectedLibraryMacro;

    [ObservableProperty]
    private BatchSlot? _moveTargetBatch;

    /// <summary>内存宏库批量加入的目标批次，可与左侧当前批次不同。</summary>
    [ObservableProperty]
    private BatchSlot? _libraryTargetBatch;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private SchedulerState _state = SchedulerState.Idle;

    [ObservableProperty]
    private string _stateText = "空闲";

    [ObservableProperty]
    private string _statusText = "就绪";

    [ObservableProperty]
    private string _currentBatchText = "—";

    [ObservableProperty]
    private string _currentMacroText = "—";

    [ObservableProperty]
    private string _nextBatchText = "—";

    [ObservableProperty]
    private string _countdownText = "—";

    [ObservableProperty]
    private string _progressCaption = "等待启动";

    [ObservableProperty]
    private string _progressPercentText = string.Empty;

    [ObservableProperty]
    private double _countdownProgress;

    [ObservableProperty]
    private bool _isIndeterminateProgress;

    [ObservableProperty]
    private string _pauseResumeText = "暂停";

    [ObservableProperty]
    private string _globalSpeedText = "1";

    [ObservableProperty]
    private string _globalStopText = "07:30:00";

    [ObservableProperty]
    private bool _globalStopEnabled = true;

    public bool CanStart => !IsActive && !Recorder.IsRecording;

    public bool CanPause => State is SchedulerState.Standby or SchedulerState.RunningMacro or SchedulerState.Cooldown;

    public bool CanResume => State == SchedulerState.Paused;

    public bool CanPauseOrResume => CanPause || CanResume;

    public bool CanSkip => State is SchedulerState.Standby or SchedulerState.RunningMacro or SchedulerState.Cooldown;

    public bool CanPreviewSelected => CanPreview && HasSelectedItem;

    public bool CanStop => IsActive;

    public bool CanPreview => !IsActive;

    public bool CanEdit => !IsActive;

    public bool HasSelectedItem => SelectedItem is not null;

    public bool HasSelectedLibraryMacro => SelectedLibraryMacro is not null;

    public bool HasSelectedLibraryMacros => SelectedLibraryMacros.Count > 0;

    public string SelectedLibrarySummary => SelectedLibraryMacros.Count switch
    {
        0 => "未选择宏",
        1 => "已选择 1 段宏",
        _ => $"已选择 {SelectedLibraryMacros.Count} 段宏"
    };

    public bool HasRecording => Plan.MacroLibrary.Count > 0;

    public bool IsTopmost
    {
        get => _plan.Topmost;
        set
        {
            if (_plan.Topmost == value)
            {
                return;
            }

            _plan.Topmost = value;
            OnPropertyChanged();
        }
    }

    public bool KeepAwake
    {
        get => _plan.KeepAwake;
        set
        {
            if (_plan.KeepAwake == value)
            {
                return;
            }

            _plan.KeepAwake = value;
            _powerPolicy.IsEnabled = value;
            _logger.Info(value ? "防休眠已开启：运行/待命/冷却期间保持系统唤醒。" : "防休眠已关闭，系统电源策略立即恢复默认。");
            OnPropertyChanged();
        }
    }

    public bool AutoRemember
    {
        get => _plan.AutoRemember;
        set
        {
            if (_plan.AutoRemember == value)
            {
                return;
            }

            _plan.AutoRemember = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RegistryStatusText));
            _logger.Info(value ? "自动记忆已开启（仅写 HKCU 注册表）。" : "自动记忆已关闭，退出时不写注册表。");
        }
    }

    public bool MinimizeToTray
    {
        get => _plan.MinimizeToTray;
        set
        {
            if (_plan.MinimizeToTray == value)
            {
                return;
            }

            _plan.MinimizeToTray = value;
            OnPropertyChanged();
        }
    }

    public string StopHotkeyText
    {
        get => _plan.StopHotkeyText;
        set
        {
            var parsed = HotkeyDefinition.TryParse(value);
            if (parsed is null || parsed.IsEmpty)
            {
                OnPropertyChanged();
                return;
            }

            var display = parsed.Display;
            if (string.Equals(_plan.StopHotkeyText, display, StringComparison.Ordinal))
            {
                return;
            }

            _plan.StopHotkeyText = display;
            _hotkeys.UpdateStopHotkey(display);
            OnPropertyChanged();
            OnPropertyChanged(nameof(StopHotkeyDisplay));
        }
    }

    public int MoveMinIntervalMs
    {
        get => _plan.MoveMinIntervalMs;
        set
        {
            if (_plan.MoveMinIntervalMs == value)
            {
                return;
            }

            _plan.MoveMinIntervalMs = value;
            OnPropertyChanged();
        }
    }

    public int MovePixelThreshold
    {
        get => _plan.MovePixelThreshold;
        set
        {
            if (_plan.MovePixelThreshold == value)
            {
                return;
            }

            _plan.MovePixelThreshold = value;
            OnPropertyChanged();
        }
    }

    public CatchUpPolicy CatchUpPolicy
    {
        get => _plan.CatchUpPolicy;
        set
        {
            if (_plan.CatchUpPolicy == value)
            {
                return;
            }

            _plan.CatchUpPolicy = value;
            _logger.Info(value == CatchUpPolicy.CatchUpImmediately
                ? "超时策略：立即补跑。"
                : "超时策略：跳过过期批次。");
            OnPropertyChanged();
        }
    }

    public void SetPlan(SchedulePlan plan)
    {
        _suppressDirty = true;
        DetachPlanEvents(_plan);
        _plan = plan;
        AttachPlanEvents(_plan);
        BatchesVm.Initialize(plan);
        MoveTargetBatch = plan.Batches.FirstOrDefault();
        LibraryTargetBatch = plan.Batches.FirstOrDefault();
        SelectedItem = null;
        SyncSelectedLibraryMacros(Array.Empty<MacroRecording>());
        SelectedLibraryMacro = plan.MacroLibrary.FirstOrDefault();
        _powerPolicy.IsEnabled = plan.KeepAwake;
        _hotkeys.UpdateStopHotkey(plan.StopHotkeyText);

        GlobalSpeedText = plan.GlobalSpeed.ToString("0.##", CultureInfo.InvariantCulture);
        GlobalStopEnabled = plan.GlobalStopTime is not null;
        GlobalStopText = plan.GlobalStopTime is { } stopTime
            ? BatchSlot.FormatTime(stopTime)
            : "07:30:00";

        OnPropertyChanged(nameof(Plan));
        OnPropertyChanged(nameof(Batches));
        OnPropertyChanged(nameof(MacroLibrary));
        OnPropertyChanged(nameof(HasRecording));
        OnPropertyChanged(nameof(IsTopmost));
        OnPropertyChanged(nameof(KeepAwake));
        OnPropertyChanged(nameof(AutoRemember));
        OnPropertyChanged(nameof(MinimizeToTray));
        OnPropertyChanged(nameof(StopHotkeyText));
        OnPropertyChanged(nameof(StopHotkeyDisplay));
        OnPropertyChanged(nameof(MoveMinIntervalMs));
        OnPropertyChanged(nameof(MovePixelThreshold));
        OnPropertyChanged(nameof(CatchUpPolicy));
        OnPropertyChanged(nameof(GlobalStopSummary));
        OnPropertyChanged(nameof(RegistryStatusText));

        _suppressDirty = false;
        RefreshOrders();
    }

    private void AttachPlanEvents(SchedulePlan plan)
    {
        plan.PropertyChanged += OnPlanPropertyChanged;
        plan.Batches.CollectionChanged += OnPlanCollectionChanged;
        plan.MacroLibrary.CollectionChanged += OnPlanCollectionChanged;
    }

    private void DetachPlanEvents(SchedulePlan plan)
    {
        plan.PropertyChanged -= OnPlanPropertyChanged;
        plan.Batches.CollectionChanged -= OnPlanCollectionChanged;
        plan.MacroLibrary.CollectionChanged -= OnPlanCollectionChanged;
    }

    private void OnPlanPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // UpdatedAt 由持久化自身写入，不能反过来标记脏数据。
        if (e.PropertyName == nameof(SchedulePlan.UpdatedAt))
        {
            return;
        }

        MarkPlanDirty();
    }

    private void OnPlanCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => MarkPlanDirty();

    private void OnPlanChanged(object? sender, EventArgs e) => MarkPlanDirty();

    /// <summary>运行期禁止修改方案；用日志而不是弹窗，避免回放的合成点击打断调度。</summary>
    private bool EnsureEditable(string action)
    {
        if (!IsActive)
        {
            return true;
        }

        _logger.Warn($"调度运行期间不能{action}，请先停止调度。");
        return false;
    }

    private void MarkPlanDirty()
    {
        if (_shuttingDown || _suppressDirty)
        {
            return;
        }

        _planDirty = true;
        _lastPlanChange = DateTimeOffset.Now;
    }

    /// <summary>方案变更后延迟写入注册表，既覆盖强杀进程前的编辑，也避免频繁写。</summary>
    private void SavePlanNow()
    {
        _planDirty = false;
        _plan.UpdatedAt = DateTimeOffset.Now;
        _stateService.Save(_plan);
    }

    /// <summary>窗口隐藏到托盘时调用：托盘里仍可能被强杀，此时也要落盘。</summary>
    public void SaveOnHide()
    {
        if (_shuttingDown || !_plan.AutoRemember)
        {
            return;
        }

        SavePlanNow();
    }

    partial void OnSelectedItemChanged(QueueItem? value)
    {
        OnPropertyChanged(nameof(HasSelectedItem));
        OnPropertyChanged(nameof(CanPreviewSelected));
    }

    partial void OnSelectedLibraryMacroChanged(MacroRecording? value)
    {
        OnPropertyChanged(nameof(HasSelectedLibraryMacro));
        OnPropertyChanged(nameof(HasRecording));
    }

    /// <summary>由列表控件在选中项变化时同步多选集合。</summary>
    public void SyncSelectedLibraryMacros(IEnumerable<MacroRecording> macros)
    {
        var items = new List<MacroRecording>();
        foreach (var macro in macros)
        {
            if (!items.Contains(macro, ReferenceEqualityComparer.Instance))
            {
                items.Add(macro);
            }
        }
        if (SelectedLibraryMacros.Count == items.Count &&
            SelectedLibraryMacros.SequenceEqual(items, ReferenceEqualityComparer.Instance))
        {
            return;
        }

        SelectedLibraryMacros.Clear();
        foreach (var macro in items)
        {
            SelectedLibraryMacros.Add(macro);
        }

        OnPropertyChanged(nameof(HasSelectedLibraryMacros));
        OnPropertyChanged(nameof(SelectedLibrarySummary));
    }

    /// <summary>按宏库中的原始顺序取出已选宏，避免批量加入顺序随点击顺序漂移。</summary>
    private List<MacroRecording> OrderedSelectedLibraryMacros()
    {
        var selected = new HashSet<MacroRecording>(SelectedLibraryMacros, ReferenceEqualityComparer.Instance);
        return _plan.MacroLibrary.Where(selected.Contains).ToList();
    }

    partial void OnIsActiveChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(CanPreviewSelected));
        OnPropertyChanged(nameof(CanEdit));
    }

    partial void OnStateChanged(SchedulerState value)
    {
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanPauseOrResume));
        OnPropertyChanged(nameof(CanSkip));
    }

    partial void OnIsPausedChanged(bool value)
    {
        PauseResumeText = value ? "继续" : "暂停";
    }

    partial void OnGlobalSpeedTextChanged(string value)
    {
        var text = (value ?? string.Empty).Trim().TrimEnd('x', 'X').Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) && speed > 0)
        {
            _plan.GlobalSpeed = Math.Clamp(speed, 0.1, 20.0);
        }
        else
        {
            GlobalSpeedText = _plan.GlobalSpeed.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    partial void OnGlobalStopEnabledChanged(bool value)
    {
        if (value)
        {
            if (_plan.GlobalStopTime is null)
            {
                _plan.GlobalStopTime = new TimeSpan(7, 30, 0);
            }

            GlobalStopText = BatchSlot.FormatTime(_plan.GlobalStopTime.Value);
        }
        else
        {
            _plan.GlobalStopTime = null;
        }

        OnPropertyChanged(nameof(GlobalStopSummary));
    }

    partial void OnGlobalStopTextChanged(string value)
    {
        if (!GlobalStopEnabled)
        {
            return;
        }

        if (!BatchSlot.TryParseClock(value, out var time))
        {
            GlobalStopText = BatchSlot.FormatTime(_plan.GlobalStopTime ?? new TimeSpan(7, 30, 0));
            return;
        }

        _plan.GlobalStopTime = time;
        OnPropertyChanged(nameof(GlobalStopSummary));
    }

    [RelayCommand]
    private void StartSchedule()
    {
        if (IsActive)
        {
            return;
        }

        if (!_plan.Batches.Any(b => b.IsEnabled))
        {
            _dialogs.Info("启动定时待命", "当前没有启用的批次，请先新增或启用至少一个批次。");
            return;
        }

        try
        {
            _logger.Info($"用户启动定时待命：方案 [{_plan.Name}]。");
            RunObserved(_engine.StartScheduleAsync(_plan), "定时调度");
        }
        catch (Exception ex)
        {
            _dialogs.Error("启动失败", ex.Message);
            _logger.Error("启动定时调度失败。", ex);
        }
    }

    [RelayCommand]
    private void RunNow()
    {
        if (IsActive)
        {
            return;
        }

        if (!_plan.Batches.Any(b => b.IsEnabled))
        {
            _dialogs.Info("立即运行", "当前没有启用的批次。");
            return;
        }

        try
        {
            _logger.Info($"用户启动立即运行：方案 [{_plan.Name}]。");
            RunObserved(_engine.RunNowAsync(_plan), "立即运行");
        }
        catch (Exception ex)
        {
            _dialogs.Error("启动失败", ex.Message);
            _logger.Error("立即运行失败。", ex);
        }
    }

    [RelayCommand]
    private void PauseResume()
    {
        if (State == SchedulerState.Paused)
        {
            _engine.Resume();
        }
        else if (CanPause)
        {
            _engine.Pause();
        }
    }

    [RelayCommand]
    private void SkipCurrent()
    {
        if (CanSkip)
        {
            _engine.SkipCurrent();
        }
    }

    [RelayCommand]
    private void EmergencyStop()
    {
        if (!IsActive)
        {
            _logger.Info("当前没有运行中的调度，无需紧急停止。");
            return;
        }

        _logger.Warn("用户点击紧急停止。");
        RunObserved(_engine.StopAsync(), "紧急停止");
    }

    [RelayCommand]
    private void ToggleRecording()
    {
        if (Recorder.IsRecording)
        {
            StopRecording();
        }
        else
        {
            StartRecording(addToBatch: false);
        }
    }

    [RelayCommand]
    private void RecordToBatch()
    {
        if (Recorder.IsRecording)
        {
            _addRecordingToBatch = true;
            StopRecording();
            return;
        }

        if (BatchesVm.SelectedBatch is null)
        {
            _dialogs.Info("录制并加入批次", "请先在左侧选择一个批次。");
            return;
        }

        StartRecording(addToBatch: true);
    }

    private void StartRecording(bool addToBatch)
    {
        if (IsActive)
        {
            _dialogs.Info("录制", "调度运行期间不能录制，请先停止调度。");
            return;
        }

        if (Recorder.IsRecording)
        {
            return;
        }

        var name = NextMacroName();
        try
        {
            _recorder.Start(new RecordingOptions
            {
                MinMoveIntervalMs = _plan.MoveMinIntervalMs,
                MovePixelThreshold = _plan.MovePixelThreshold
            });
            _addRecordingToBatch = addToBatch;
            Recorder.MarkStarted(name, addToBatch);
            OnPropertyChanged(nameof(CanStart));
            _logger.Info($"开始录制宏 [{name}]（完成后自动进入内存宏库，不产生文件）。");
        }
        catch (Exception ex)
        {
            _dialogs.Error("无法开始录制", ex.Message);
            _logger.Error("启动录制失败。", ex);
        }
    }

    private void StopRecording()
    {
        if (!Recorder.IsRecording)
        {
            return;
        }

        try
        {
            // 丢弃结尾 300ms：停止按钮那一下点击不应成为宏的一部分。
            var macro = _recorder.Stop(Recorder.MacroName, trimTailMs: 300);
            _plan.MacroLibrary.Add(macro);
            SelectedLibraryMacro = macro;
            OnPropertyChanged(nameof(HasRecording));

            var addedToBatch = false;
            if (_addRecordingToBatch && BatchesVm.SelectedBatch is not null)
            {
                AddMemoryItemToBatch(BatchesVm.SelectedBatch, macro);
                addedToBatch = true;
            }

            Recorder.MarkStopped(macro.Name, macro.EventCount, addedToBatch);
            _logger.Info($"宏 [{macro.Name}] 已{(addedToBatch ? "加入当前批次并" : string.Empty)}存入内存宏库（{macro.EventCount} 个事件）。");
            OnPropertyChanged(nameof(CanStart));
        }
        catch (Exception ex)
        {
            Recorder.MarkStopped(null, 0, false);
            _dialogs.Error("停止录制失败", ex.Message);
            _logger.Error("停止录制失败。", ex);
        }
    }

    [RelayCommand]
    private void ImportMacro()
    {
        var path = _dialogs.OpenFile(
            "导入外部宏",
            "宏文件 (*.mflow.json;*.rec;*.json)|*.mflow.json;*.rec;*.json|所有文件 (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var macro = _macroLoader.Load(path);
            macro = EnsureUniqueMacroName(macro);
            _plan.MacroLibrary.Add(macro);
            SelectedLibraryMacro = macro;
            OnPropertyChanged(nameof(HasRecording));
            _logger.Info($"已导入外部宏 [{macro.Name}]（{macro.EventCount} 个事件），仅读入内存，源文件未修改。");
        }
        catch (Exception ex)
        {
            _dialogs.Error("导入失败", $"无法导入宏文件：\n{path}\n\n{ex.Message}");
            _logger.Error($"导入外部宏失败：{path}", ex);
        }
    }

    [RelayCommand]
    private void AddExternalToBatch()
    {
        var batch = BatchesVm.SelectedBatch;
        if (batch is null)
        {
            _dialogs.Info("导入到批次", "请先选择一个批次。");
            return;
        }

        var path = _dialogs.OpenFile(
            "导入外部宏到当前批次",
            "宏文件 (*.mflow.json;*.rec;*.json)|*.mflow.json;*.rec;*.json|所有文件 (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var macro = _macroLoader.Load(path);
            var item = new QueueItem
            {
                MacroName = macro.Name,
                SourceKind = MacroSourceKind.ExternalFile,
                FilePath = path,
                InlineMacro = macro,
                RepeatCount = 1
            };
            batch.Items.Add(item);
            SelectedItem = item;
            RefreshOrders();
            BatchesVm.RefreshCounts();
            _logger.Info($"已将外部宏 [{macro.Name}] 加入批次 [{batch.Name}]（运行时按路径读取）。");
        }
        catch (Exception ex)
        {
            _dialogs.Error("导入失败", $"无法读取宏文件：\n{path}\n\n{ex.Message}");
            _logger.Error($"导入外部宏到批次失败：{path}", ex);
        }
    }

    [RelayCommand]
    private void SaveCurrentMacro()
    {
        var macro = SelectedItem?.InlineMacro ?? SelectedLibraryMacro ?? _plan.MacroLibrary.FirstOrDefault();
        if (macro is null)
        {
            _dialogs.Info("另存为宏", "当前没有可导出的宏，请先录制或导入。");
            return;
        }

        var path = _dialogs.SaveFile(
            "另存当前宏",
            "MacroFlow 宏 (*.mflow.json)|*.mflow.json|JSON 文件 (*.json)|*.json",
            SanitizeFileName(macro.Name) + ModernMacroCodec.FileExtension,
            ModernMacroCodec.FileExtension);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            _export.SaveMacro(path, macro);
            _logger.Info($"宏 [{macro.Name}] 已导出到：{path}");
        }
        catch (Exception ex)
        {
            _dialogs.Error("导出失败", "宏写入失败：" + ex.Message);
            _logger.Error($"导出宏失败：{path}", ex);
        }
    }

    [RelayCommand]
    private void ExportPlan()
    {
        var path = _dialogs.SaveFile(
            "导出方案",
            "MacroFlow 方案 (*.mflowplan.json)|*.mflowplan.json|JSON 文件 (*.json)|*.json",
            $"MacroFlow_{SanitizeFileName(_plan.Name)}.mflowplan.json",
            ".mflowplan.json");

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            _export.SavePlan(path, _plan);
            _logger.Info($"方案已导出到：{path}");
        }
        catch (Exception ex)
        {
            _dialogs.Error("导出方案失败", ex.Message);
            _logger.Error("导出方案失败。", ex);
        }
    }

    [RelayCommand]
    private void ImportPlan()
    {
        if (IsActive)
        {
            _dialogs.Info("导入方案", "请先停止当前调度，再导入方案。");
            return;
        }

        var path = _dialogs.OpenFile("导入方案", "MacroFlow 方案 (*.mflowplan.json;*.json)|*.mflowplan.json;*.json|所有文件 (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var plan = _planFiles.LoadPlan(path);
            SetPlan(plan);
            _logger.Info($"方案已从文件载入：{path}（{plan.Batches.Count} 个批次）。");
        }
        catch (Exception ex)
        {
            _dialogs.Error("载入方案失败", ex.Message);
            _logger.Error($"载入方案失败：{path}", ex);
        }
    }

    [RelayCommand]
    private void OpenSettings()
    {
        var window = new SettingsWindow
        {
            Owner = Application.Current?.MainWindow,
            DataContext = this
        };
        window.ShowDialog();
    }

    [RelayCommand]
    private void ClearRegistryMemory()
    {
        if (!_dialogs.Confirm(
                "清除本机记忆痕迹",
                "将删除注册表项 HKCU\\Software\\MacroFlow，并关闭自动记忆，确保退出后不留痕迹。\n\n继续？"))
        {
            return;
        }

        try
        {
            _stateService.Clear();
            AutoRemember = false;
            OnPropertyChanged(nameof(AutoRemember));
            _dialogs.Info("已清除", "本机注册表记忆已删除，自动记忆已关闭。\n程序运行期间不会产生任何磁盘文件。");
        }
        catch (Exception ex)
        {
            _dialogs.Error("清除失败", ex.Message);
        }
    }

    [RelayCommand]
    private void AddSelectedMacroToBatch()
    {
        var macro = SelectedLibraryMacro;
        var batch = BatchesVm.SelectedBatch;
        if (macro is null)
        {
            _dialogs.Info("加入批次", "请先在内存宏库中选择一段宏。");
            return;
        }

        if (batch is null)
        {
            _dialogs.Info("加入批次", "请先在左侧选择一个批次。");
            return;
        }

        AddMemoryItemToBatch(batch, macro);
    }

    [RelayCommand]
    private void AddSelectedMacrosToBatch()
    {
        if (!EnsureEditable("批量加入宏"))
        {
            return;
        }

        var macros = OrderedSelectedLibraryMacros();
        if (macros.Count == 0)
        {
            _dialogs.Info("批量加入", "请先在内存宏库中选择至少一段宏。");
            return;
        }

        var batch = LibraryTargetBatch ?? BatchesVm.SelectedBatch;
        if (batch is null)
        {
            _dialogs.Info("批量加入", "请先选择目标批次。");
            return;
        }

        foreach (var macro in macros)
        {
            batch.Items.Add(new QueueItem
            {
                MacroName = macro.Name,
                SourceKind = MacroSourceKind.Memory,
                MacroId = macro.Id,
                InlineMacro = macro,
                RepeatCount = 1
            });
        }

        if (!ReferenceEquals(BatchesVm.SelectedBatch, batch))
        {
            BatchesVm.SelectedBatch = batch;
        }

        SelectedItem = batch.Items[^1];
        RefreshOrders();
        BatchesVm.RefreshCounts();
        _logger.Info($"已将 {macros.Count} 段宏批量加入批次 [{batch.Name}]（共 {batch.Items.Count} 项）。");
    }

    [RelayCommand]
    private void AddMacroToBatch(MacroRecording? macro)
    {
        if (macro is null)
        {
            return;
        }

        var batch = LibraryTargetBatch ?? BatchesVm.SelectedBatch;
        if (batch is null)
        {
            _dialogs.Info("加入批次", "请先选择目标批次。");
            return;
        }

        AddMemoryItemToBatch(batch, macro);
    }

    private void AddMemoryItemToBatch(BatchSlot batch, MacroRecording macro)
    {
        if (!EnsureEditable("修改任务队列"))
        {
            return;
        }

        var item = new QueueItem
        {
            MacroName = macro.Name,
            SourceKind = MacroSourceKind.Memory,
            MacroId = macro.Id,
            InlineMacro = macro,
            RepeatCount = 1
        };
        batch.Items.Add(item);
        SelectedItem = item;
        RefreshOrders();
        BatchesVm.RefreshCounts();
        _logger.Info($"宏 [{macro.Name}] 已加入批次 [{batch.Name}]（共 {batch.Items.Count} 项）。");
    }

    [RelayCommand]
    private void RemoveItem()
    {
        if (!EnsureEditable("修改任务队列"))
        {
            return;
        }

        var item = SelectedItem;
        var batch = BatchesVm.SelectedBatch;
        if (item is null || batch is null)
        {
            return;
        }

        var index = batch.Items.IndexOf(item);
        batch.Items.Remove(item);
        SelectedItem = batch.Items.Count == 0 ? null : batch.Items[Math.Clamp(index, 0, batch.Items.Count - 1)];
        RefreshOrders();
        BatchesVm.RefreshCounts();
        _logger.Info($"已从批次 [{batch.Name}] 移除宏项 [{item.MacroName}]。");
    }

    [RelayCommand]
    private void MoveItemUp()
    {
        MoveItem(-1);
    }

    [RelayCommand]
    private void MoveItemDown()
    {
        MoveItem(1);
    }

    [RelayCommand]
    private void MoveItemTop()
    {
        if (!EnsureEditable("调整任务顺序"))
        {
            return;
        }

        var item = SelectedItem;
        var batch = BatchesVm.SelectedBatch;
        if (item is null || batch is null)
        {
            return;
        }

        var index = batch.Items.IndexOf(item);
        if (index > 0)
        {
            batch.Items.Move(index, 0);
            SelectedItem = item;
            RefreshOrders();
        }
    }

    private void MoveItem(int offset)
    {
        if (!EnsureEditable("调整任务顺序"))
        {
            return;
        }

        var item = SelectedItem;
        var batch = BatchesVm.SelectedBatch;
        if (item is null || batch is null)
        {
            return;
        }

        var index = batch.Items.IndexOf(item);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= batch.Items.Count)
        {
            return;
        }

        batch.Items.Move(index, target);
        SelectedItem = item;
        RefreshOrders();
    }

    [RelayCommand]
    private void CopyItem()
    {
        if (!EnsureEditable("复制任务"))
        {
            return;
        }

        var item = SelectedItem;
        var batch = BatchesVm.SelectedBatch;
        if (item is null || batch is null)
        {
            return;
        }

        var clone = item.Clone();
        clone.MacroName = item.MacroName + " 副本";
        batch.Items.Insert(batch.Items.IndexOf(item) + 1, clone);
        SelectedItem = clone;
        RefreshOrders();
        BatchesVm.RefreshCounts();
        _logger.Info($"已复制宏项 [{item.MacroName}]。");
    }

    [RelayCommand]
    private void MoveItemToBatch()
    {
        if (!EnsureEditable("跨批次移动任务"))
        {
            return;
        }

        var item = SelectedItem;
        var source = BatchesVm.SelectedBatch;
        var target = MoveTargetBatch;
        if (item is null || source is null || target is null || ReferenceEquals(source, target))
        {
            return;
        }

        source.Items.Remove(item);
        target.Items.Add(item);
        BatchesVm.SelectedBatch = target;
        SelectedItem = item;
        RefreshOrders();
        BatchesVm.RefreshCounts();
        _logger.Info($"宏项 [{item.MacroName}] 已移动到批次 [{target.Name}]。");
    }

    [RelayCommand]
    private void PreviewItem()
    {
        var item = SelectedItem;
        if (item is null)
        {
            return;
        }

        MacroRecording? macro = item.InlineMacro;
        if (item.SourceKind == MacroSourceKind.ExternalFile)
        {
            if (string.IsNullOrWhiteSpace(item.FilePath))
            {
                return;
            }

            try
            {
                macro = _macroLoader.Load(item.FilePath);
            }
            catch (Exception ex)
            {
                _dialogs.Error("试播失败", ex.Message);
                _logger.Error($"试播外部宏失败：{item.FilePath}", ex);
                return;
            }
        }

        if (macro is null || macro.IsEmpty)
        {
            _dialogs.Info("试播", "该宏内容为空，无法试播。");
            return;
        }

        PreviewMacroCore(macro, item.MacroName);
    }

    [RelayCommand]
    private void PreviewMacro(MacroRecording? macro)
    {
        if (macro is null)
        {
            return;
        }

        PreviewMacroCore(macro, macro.Name);
    }

    private void PreviewMacroCore(MacroRecording macro, string label) =>
        PreviewMacrosCore(new[] { macro }, label, "单宏试播");

    [RelayCommand]
    private void PreviewSelectedMacros()
    {
        var macros = OrderedSelectedLibraryMacros();
        if (macros.Count == 0)
        {
            _dialogs.Info("批量试播", "请先在内存宏库中选择至少一段宏。");
            return;
        }

        PreviewMacrosCore(macros, $"{macros.Count} 段宏", "批量试播");
    }

    private void PreviewMacrosCore(IReadOnlyList<MacroRecording> macros, string label, string planName)
    {
        if (IsActive)
        {
            _dialogs.Info("试播", "调度正在运行，请先停止后再试播。");
            return;
        }

        var batch = new BatchSlot
        {
            Name = "试播",
            TriggerMode = BatchTriggerMode.OneTime,
            OneTimeAt = DateTimeOffset.Now
        };

        foreach (var macro in macros)
        {
            batch.Items.Add(new QueueItem
            {
                MacroName = macro.Name,
                SourceKind = MacroSourceKind.Memory,
                MacroId = macro.Id,
                InlineMacro = macro,
                RepeatCount = 1
            });
        }

        var temp = new SchedulePlan
        {
            Name = planName,
            GlobalSpeed = _plan.GlobalSpeed,
            GlobalStopTime = null,
            KeepAwake = false
        };
        temp.Batches.Add(batch);

        _logger.Info($"开始试播 {label}（倍速 {_plan.GlobalSpeed:0.##}x）。");
        RunObserved(_engine.RunNowAsync(temp), "试播");
    }

    [RelayCommand]
    private void RenameMacro(MacroRecording? macro)
    {
        if (!EnsureEditable("重命名宏"))
        {
            return;
        }

        if (macro is null)
        {
            return;
        }

        var name = _dialogs.Prompt("重命名宏", "输入新的宏名称：", macro.Name);
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == macro.Name)
        {
            return;
        }

        var renamed = macro.WithName(name);
        var index = _plan.MacroLibrary.IndexOf(macro);
        if (index >= 0)
        {
            _plan.MacroLibrary[index] = renamed;
        }

        foreach (var batch in _plan.Batches)
        {
            foreach (var item in batch.Items.Where(i => i.MacroId == macro.Id))
            {
                item.MacroName = renamed.Name;
                item.InlineMacro = renamed;
            }
        }

        if (ReferenceEquals(SelectedLibraryMacro, macro))
        {
            SelectedLibraryMacro = renamed;
        }

        _logger.Info($"宏 [{macro.Name}] 已重命名为 [{renamed.Name}]。");
    }

    [RelayCommand]
    private void DeleteMacro(MacroRecording? macro)
    {
        if (!EnsureEditable("删除宏"))
        {
            return;
        }

        if (macro is null)
        {
            return;
        }

        if (!_dialogs.Confirm("删除宏", $"从内存宏库删除 [{macro.Name}]？\n已加入批次的副本不受影响。"))
        {
            return;
        }

        _plan.MacroLibrary.Remove(macro);
        if (ReferenceEquals(SelectedLibraryMacro, macro))
        {
            SelectedLibraryMacro = _plan.MacroLibrary.FirstOrDefault();
        }

        OnPropertyChanged(nameof(HasRecording));
        _logger.Info($"已从内存宏库删除 [{macro.Name}]。");
    }

    [RelayCommand]
    private void DeleteSelectedMacros()
    {
        if (!EnsureEditable("批量删除宏"))
        {
            return;
        }

        var macros = OrderedSelectedLibraryMacros();
        if (macros.Count == 0)
        {
            _dialogs.Info("批量删除", "请先在内存宏库中选择至少一段宏。");
            return;
        }

        var preview = string.Join("、", macros.Take(3).Select(m => m.Name));
        var suffix = macros.Count > 3 ? " 等" : string.Empty;
        if (!_dialogs.Confirm("批量删除宏", $"从内存宏库删除选中的 {macros.Count} 段宏（{preview}{suffix}）？\n已加入批次的副本不受影响。"))
        {
            return;
        }

        foreach (var macro in macros)
        {
            _plan.MacroLibrary.Remove(macro);
        }

        if (SelectedLibraryMacro is { } selected && macros.Contains(selected, ReferenceEqualityComparer.Instance))
        {
            SelectedLibraryMacro = _plan.MacroLibrary.FirstOrDefault();
        }

        SyncSelectedLibraryMacros(Array.Empty<MacroRecording>());
        OnPropertyChanged(nameof(HasRecording));
        _logger.Info($"已从内存宏库批量删除 {macros.Count} 段宏。");
    }

    private void RefreshOrders()
    {
        foreach (var batch in _plan.Batches)
        {
            for (var i = 0; i < batch.Items.Count; i++)
            {
                batch.Items[i].Order = i + 1;
            }
        }
    }

    private string NextMacroName()
    {
        for (var i = 1; i < 10000; i++)
        {
            var name = $"宏_{i:00}";
            if (!_plan.MacroLibrary.Any(m => string.Equals(m.Name, name, StringComparison.Ordinal)))
            {
                return name;
            }
        }

        return "宏_" + DateTime.Now.ToString("HHmmss", CultureInfo.InvariantCulture);
    }

    private MacroRecording EnsureUniqueMacroName(MacroRecording macro)
    {
        var baseName = string.IsNullOrWhiteSpace(macro.Name) ? "导入宏" : macro.Name.Trim();
        var name = baseName;
        var suffix = 2;
        while (_plan.MacroLibrary.Any(m => string.Equals(m.Name, name, StringComparison.Ordinal)))
        {
            name = $"{baseName}_{suffix++}";
        }

        return name == baseName ? macro : macro.WithName(name);
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return string.IsNullOrWhiteSpace(name) ? "MacroFlow" : name.Trim();
    }

    private void OnBatchesPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BatchSchedulerViewModel.SelectedBatch))
        {
            MoveTargetBatch = BatchesVm.SelectedBatch;
            LibraryTargetBatch = BatchesVm.SelectedBatch;
            SelectedItem = null;
            RefreshOrders();
            OnPropertyChanged(nameof(HasSelectedItem));
        }
    }

    private void OnEngineSnapshotChanged(object? sender, SchedulerSnapshot snapshot)
    {
        Dispatch(() => ApplySnapshot(snapshot));
    }

    private void ApplySnapshot(SchedulerSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        State = snapshot.State;
        StateText = StateLabel(snapshot.State);
        StatusText = snapshot.StatusText;
        CurrentBatchText = snapshot.CurrentBatchName ?? "—";
        CurrentMacroText = snapshot.CurrentItemTotal > 0 && snapshot.CurrentMacroName is not null
            ? $"{snapshot.CurrentMacroName} ({snapshot.CurrentItemNumber}/{snapshot.CurrentItemTotal})"
            : snapshot.CurrentMacroName ?? "—";
        NextBatchText = snapshot.NextBatchName is not null && snapshot.NextBatchAt is { } nextAt
            ? $"{snapshot.NextBatchName} · {nextAt:MM-dd HH:mm:ss}"
            : "—";
        IsActive = snapshot.IsActive;
        IsPaused = snapshot.State == SchedulerState.Paused;
        _hotkeys.IsArmed = snapshot.IsActive;

        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanPauseOrResume));
        OnPropertyChanged(nameof(CanSkip));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(CanPreviewSelected));
        OnPropertyChanged(nameof(CanEdit));

        var target = snapshot.State switch
        {
            SchedulerState.Standby => snapshot.StandbyUntil,
            SchedulerState.Cooldown => snapshot.CooldownEndsAt,
            SchedulerState.Paused => snapshot.PausedFrom == SchedulerPauseOrigin.Cooldown
                ? snapshot.CooldownEndsAt
                : snapshot.StandbyUntil,
            _ => null
        };

        if (target != _countdownTarget)
        {
            _countdownTarget = target;
            _countdownObservedAt = DateTimeOffset.Now;
            _countdownTotalSeconds = target is null
                ? 0
                : Math.Max(1, (target.Value - _countdownObservedAt).TotalSeconds);
        }

        UpdateCountdown(snapshot);
    }

    private void UpdateCountdown(SchedulerSnapshot snapshot)
    {
        if (snapshot.State == SchedulerState.Paused)
        {
            CountdownText = "已暂停";
            ProgressCaption = "已暂停";
            IsIndeterminateProgress = false;
            CountdownProgress = 0;
            ProgressPercentText = "—";
            return;
        }

        if (snapshot.State == SchedulerState.RunningMacro)
        {
            CountdownText = "执行中…";
            ProgressCaption = "当前宏执行中";
            IsIndeterminateProgress = true;
            ProgressPercentText = string.Empty;
            return;
        }

        IsIndeterminateProgress = false;

        if (_countdownTarget is null)
        {
            CountdownText = snapshot.State == SchedulerState.Idle ? "—" : "等待调度";
            ProgressCaption = snapshot.State == SchedulerState.Idle ? "等待启动" : "调度进行中";
            CountdownProgress = 0;
            ProgressPercentText = string.Empty;
            return;
        }

        var remaining = _countdownTarget.Value - DateTimeOffset.Now;
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        var isCooldown = snapshot.State == SchedulerState.Cooldown;
        CountdownText = $"{(isCooldown ? "冷却剩余" : "距下一批次")} {FormatDuration(remaining)}";
        ProgressCaption = isCooldown ? "冷却倒计时" : "下一批次倒计时";

        if (_countdownTotalSeconds > 0)
        {
            CountdownProgress = Math.Clamp((1 - remaining.TotalSeconds / _countdownTotalSeconds) * 100, 0, 100);
            ProgressPercentText = $"{CountdownProgress:0}%";
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (Recorder.IsRecording)
        {
            Recorder.UpdateCount(_recorder.EventCount);
        }

        UpdateCountdown(_engine.Snapshot);

        if (_planDirty && _plan.AutoRemember && !_shuttingDown &&
            DateTimeOffset.Now - _lastPlanChange > TimeSpan.FromMilliseconds(1500))
        {
            SavePlanNow();
        }
    }

    private void OnHotkeyStopRequested(object? sender, EventArgs e)
    {
        Dispatch(() =>
        {
            if (!_engine.IsActive)
            {
                return;
            }

            _logger.Warn($"[HOTKEY] 紧急停止热键 {_hotkeys.StopHotkey.Display} / Pause 已触发。");
            RunObserved(_engine.StopAsync(), "热键紧急停止");
        });
    }

    private void Dispatch(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return;
        }

        try
        {
            _dispatcher.BeginInvoke(action, DispatcherPriority.Background);
        }
        catch (TaskCanceledException)
        {
            // 程序退出中。
        }
    }

    private async void RunObserved(Task task, string context)
    {
        try
        {
            await task.ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Error($"{context}任务异常结束。", ex);
        }
    }

    private static string StateLabel(SchedulerState state)
    {
        return state switch
        {
            SchedulerState.Idle => "空闲",
            SchedulerState.Standby => "待命",
            SchedulerState.RunningMacro => "执行宏",
            SchedulerState.Cooldown => "冷却中",
            SchedulerState.Paused => "已暂停",
            SchedulerState.Stopping => "停止中",
            SchedulerState.Completed => "已完成",
            SchedulerState.Aborted => "已中止",
            _ => "空闲"
        };
    }

    private static string FormatDuration(TimeSpan span)
    {
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes:00}:{span.Seconds:00}";
    }

    public void SaveOnExit()
    {
        if (_shuttingDown)
        {
            return;
        }

        _shuttingDown = true;
        _timer.Stop();

        if (Recorder.IsRecording)
        {
            try
            {
                _recorder.Abort();
                _logger.Warn("退出时放弃未完成的录制。");
            }
            catch
            {
                // 忽略退出路径异常。
            }
        }

        if (_engine.IsActive)
        {
            try
            {
                _engine.StopAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger.Warn("退出时停止调度失败：" + ex.Message);
            }
        }

        if (_plan.AutoRemember)
        {
            SavePlanNow();
        }
        else
        {
            _logger.Info("自动记忆已关闭，退出时未写入注册表。");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _engine.SnapshotChanged -= OnEngineSnapshotChanged;
        _hotkeys.StopRequested -= OnHotkeyStopRequested;
        BatchesVm.PropertyChanged -= OnBatchesPropertyChanged;
        BatchesVm.PlanChanged -= OnPlanChanged;
        DetachPlanEvents(_plan);
    }
}
