using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Models;

namespace MacroFlow.Win32;

/// <summary>
/// 防系统休眠。仅在明确要求时保持唤醒，关闭或回到空闲后立即恢复默认电源策略。
/// </summary>
public sealed class PowerManager : IPowerManager, IDisposable
{
    private readonly IAppLogger? _logger;
    private readonly object _gate = new();
    private bool _active;
    private bool _disposed;

    public PowerManager(IAppLogger? logger = null)
    {
        _logger = logger;
    }

    public bool IsKeepingAwake
    {
        get
        {
            lock (_gate)
            {
                return _active;
            }
        }
    }

    public void SetKeepAwake(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed || _active == enabled)
            {
                return;
            }

            var flags = enabled
                ? NativeMethods.EsContinuous | NativeMethods.EsSystemRequired
                : NativeMethods.EsContinuous;

            if (NativeMethods.SetThreadExecutionState(flags) == 0)
            {
                _logger?.Warn("SetThreadExecutionState 调用失败，系统电源策略未改变。");
                return;
            }

            _active = enabled;

            if (enabled)
            {
                _logger?.Info("已启用运行时防休眠（ES_CONTINUOUS | ES_SYSTEM_REQUIRED）。");
            }
            else
            {
                _logger?.Info("已释放防休眠，系统恢复默认电源策略（ES_CONTINUOUS）。");
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_active)
            {
                NativeMethods.SetThreadExecutionState(NativeMethods.EsContinuous);
                _active = false;
            }
        }
    }
}
