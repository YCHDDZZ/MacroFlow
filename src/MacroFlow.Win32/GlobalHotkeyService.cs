using System.ComponentModel;
using System.Runtime.InteropServices;
using MacroFlow.Core.Abstractions;

namespace MacroFlow.Win32;

/// <summary>
/// 全局紧急停止热键监听（底层键盘钩子）。只在调度/回放活动时吞掉热键，
/// 空闲态完全放行，避免与系统或其他软件冲突。
/// </summary>
public sealed class GlobalHotkeyService : IGlobalHotkeyService
{
    private readonly IAppLogger? _logger;
    private readonly object _gate = new();

    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;
    private NativeMethods.LowLevelProc? _hookProc;
    private TaskCompletionSource<bool>? _ready;
    private volatile bool _armed;
    private volatile bool _running;
    private volatile bool _disposed;
    private HotkeyDefinition _stopHotkey = HotkeyDefinition.TryParse("Ctrl+Shift+Alt+P") ?? HotkeyDefinition.Empty;

    public GlobalHotkeyService(IAppLogger? logger = null)
    {
        _logger = logger;
    }

    public event EventHandler? StopRequested;

    public bool IsArmed
    {
        get => _armed;
        set => _armed = value;
    }

    public HotkeyDefinition StopHotkey => _stopHotkey;

    public void Start()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(GlobalHotkeyService));
        }

        TaskCompletionSource<bool> ready;
        lock (_gate)
        {
            if (_running)
            {
                return;
            }

            _running = true;
            _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ready = _ready;
            _hookProc = HookCallback;
            _thread = new Thread(HookThread)
            {
                IsBackground = true,
                Name = "MacroFlow.HotkeyHook"
            };
            _thread.Start();
        }

        if (!ready.Task.Wait(TimeSpan.FromSeconds(3)))
        {
            _logger?.Warn("全局热键钩子启动超时，紧急停止热键可能不可用。");
        }
    }

    public void UpdateStopHotkey(string hotkeyText)
    {
        var parsed = HotkeyDefinition.TryParse(hotkeyText);
        if (parsed is null || parsed.IsEmpty)
        {
            _logger?.Warn($"无法解析紧急停止热键“{hotkeyText}”，已保留 {_stopHotkey.Display}。");
            return;
        }

        _stopHotkey = parsed;
        _logger?.Info($"紧急停止热键已更新为 {parsed.Display}（Pause 键始终有效）。");
    }

    private void HookThread()
    {
        _threadId = NativeMethods.GetCurrentThreadId();
        NativeMethods.PeekMessage(out _, IntPtr.Zero, 0, 0, 0);

        try
        {
            _hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WhKeyboardLl,
                _hookProc!,
                NativeMethods.GetModuleHandle(null),
                0);

            if (_hook == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                _logger?.Error($"安装全局热键钩子失败：{new Win32Exception(error).Message}");
                _ready?.TrySetResult(false);
                return;
            }

            _ready?.TrySetResult(true);
            _logger?.Info($"全局紧急停止热键已就绪：{_stopHotkey.Display} / Pause。");

            while (NativeMethods.GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessage(ref message);
            }
        }
        catch (Exception ex)
        {
            _logger?.Error("全局热键消息循环异常。", ex);
            _ready?.TrySetResult(false);
        }
        finally
        {
            if (_hook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }

            _running = false;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var message = (uint)(wParam.ToInt64() & 0xFFFF);
                if ((message is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown) && _armed)
                {
                    var data = Marshal.PtrToStructure<NativeMethods.KbdllHookStruct>(lParam);
                    if ((data.Flags & NativeMethods.LlkhfInjected) == 0)
                    {
                        var vk = (int)data.VkCode;
                        if (vk == NativeMethods.VkPause || MatchesStopHotkey(vk))
                        {
                            var handler = StopRequested;
                            if (handler is not null)
                            {
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    try
                                    {
                                        handler(this, EventArgs.Empty);
                                    }
                                    catch (Exception ex)
                                    {
                                        _logger?.Error("紧急停止热键处理程序异常。", ex);
                                    }
                                });
                            }

                            return new IntPtr(1);
                        }
                    }
                }
            }
            catch
            {
                // 钩子回调绝不能抛出异常。
            }
        }

        return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private bool MatchesStopHotkey(int virtualKey)
    {
        var hotkey = _stopHotkey;
        if (hotkey.IsEmpty || hotkey.VirtualKey != virtualKey)
        {
            return false;
        }

        var current = 0u;
        if (IsDown(NativeMethods.VkControl))
        {
            current |= HotkeyDefinition.ModControl;
        }

        if (IsDown(NativeMethods.VkShift))
        {
            current |= HotkeyDefinition.ModShift;
        }

        if (IsDown(NativeMethods.VkMenu))
        {
            current |= HotkeyDefinition.ModAlt;
        }

        if (IsDown(NativeMethods.VkLWin) || IsDown(NativeMethods.VkRWin))
        {
            current |= HotkeyDefinition.ModWin;
        }

        return current == hotkey.Modifiers;
    }

    private static bool IsDown(int virtualKey)
    {
        return (NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _armed = false;
        Thread? thread;

        lock (_gate)
        {
            thread = _thread;
            _thread = null;
        }

        if (thread is not null && thread.IsAlive)
        {
            NativeMethods.PostThreadMessage(_threadId, NativeMethods.WmQuit, IntPtr.Zero, IntPtr.Zero);
            thread.Join(TimeSpan.FromSeconds(2));
        }

        _running = false;
    }
}
