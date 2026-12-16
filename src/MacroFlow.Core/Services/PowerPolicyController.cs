using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Models;
using MacroFlow.Core.Scheduling;

namespace MacroFlow.Core.Services;

/// <summary>
/// 将“运行时防休眠”开关与调度状态绑定：
/// 仅当开关开启且引擎处于 Standby / RunningMacro / Cooldown 时保活，
/// 其余状态（含 Idle、Paused、Stopping）立即释放电源策略。
/// </summary>
public sealed class PowerPolicyController : IDisposable
{
    private readonly IPowerManager _power;
    private readonly SchedulerEngine _engine;
    private readonly object _gate = new();
    private bool _enabled;
    private bool _lastApplied;
    private bool _disposed;

    public PowerPolicyController(IPowerManager power, SchedulerEngine engine, bool enabled = true)
    {
        _power = power ?? throw new ArgumentNullException(nameof(power));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _enabled = enabled;
        _engine.SnapshotChanged += OnSnapshotChanged;
        Apply(_engine.Snapshot);
    }

    public bool IsEnabled
    {
        get
        {
            lock (_gate)
            {
                return _enabled;
            }
        }
        set
        {
            lock (_gate)
            {
                if (_enabled == value)
                {
                    return;
                }

                _enabled = value;
            }

            Apply(_engine.Snapshot);
        }
    }

    public void Apply(SchedulerSnapshot snapshot)
    {
        bool shouldKeepAwake;
        lock (_gate)
        {
            shouldKeepAwake = _enabled && snapshot.State is SchedulerState.Standby
                or SchedulerState.RunningMacro
                or SchedulerState.Cooldown;

            if (_lastApplied == shouldKeepAwake)
            {
                return;
            }

            _lastApplied = shouldKeepAwake;
        }

        _power.SetKeepAwake(shouldKeepAwake);
    }

    private void OnSnapshotChanged(object? sender, SchedulerSnapshot snapshot)
    {
        Apply(snapshot);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engine.SnapshotChanged -= OnSnapshotChanged;

        if (_lastApplied)
        {
            _lastApplied = false;
            _power.SetKeepAwake(false);
        }
    }
}
