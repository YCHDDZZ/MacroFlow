using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Models;
using MacroFlow.Core.Services;

namespace MacroFlow.Win32;

/// <summary>
/// 基于 WH_MOUSE_LL / WH_KEYBOARD_LL 的录制器。
/// 钩子运行在独立消息泵线程，回调只做轻量入队，绝不阻塞系统输入。
/// </summary>
public sealed class LowLevelInputRecorder : IInputRecorder, IDisposable
{
    private readonly IAppLogger? _logger;
    private readonly object _gate = new();

    private Thread? _thread;
    private uint _threadId;
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private NativeMethods.LowLevelProc? _mouseProc;
    private NativeMethods.LowLevelProc? _keyboardProc;
    private RecordingSession? _session;
    private Stopwatch? _stopwatch;
    private TaskCompletionSource<bool>? _ready;
    private volatile bool _recording;
    private bool _disposed;

    public LowLevelInputRecorder(IAppLogger? logger = null)
    {
        _logger = logger;
    }

    public bool IsRecording => _recording;

    public int EventCount
    {
        get
        {
            lock (_gate)
            {
                return _session?.Count ?? 0;
            }
        }
    }

    public void Start(RecordingOptions options)
    {
        ThrowIfDisposed();
        TaskCompletionSource<bool> ready;

        lock (_gate)
        {
            if (_recording)
            {
                throw new InvalidOperationException("录制已在进行中。");
            }

            var bounds = ScreenMetrics.GetVirtualScreenBounds();
            _session = new RecordingSession(bounds, options);
            _stopwatch = Stopwatch.StartNew();
            _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ready = _ready;
            _mouseProc = MouseHookCallback;
            _keyboardProc = KeyboardHookCallback;
            _recording = true;
            _thread = new Thread(HookThread)
            {
                IsBackground = true,
                Name = "MacroFlow.InputRecorder",
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
        }

        try
        {
            if (!ready.Task.Wait(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException("录制钩子线程在 5 秒内未就绪。");
            }

            ready.Task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Abort();
            throw new InvalidOperationException("无法启动全局键鼠录制钩子：" + ex.Message, ex);
        }

        _logger?.Info($"开始录制（屏幕 {_session?.Bounds.Width}x{_session?.Bounds.Height}，移动采样 ≥{options.MinMoveIntervalMs}ms / {options.MovePixelThreshold}px）。");
    }

    public MacroRecording Stop(string name, double trimTailMs = 0)
    {
        RecordingSession? session;
        Thread? thread;

        lock (_gate)
        {
            if (!_recording || _session is null)
            {
                throw new InvalidOperationException("当前没有正在进行的录制。");
            }

            _recording = false;
            session = _session;
            thread = _thread;
            _session = null;
        }

        StopHookThread(thread);

        var recording = session.Complete(name, trimTailMs: trimTailMs);

        lock (_gate)
        {
            _thread = null;
            _stopwatch = null;
            _ready = null;
        }

        _logger?.Info($"录制结束：宏 [{recording.Name}]，共 {recording.EventCount} 个事件，时长 {recording.DurationMs / 1000.0:0.00} 秒。");
        return recording;
    }

    public void Abort()
    {
        Thread? thread;

        lock (_gate)
        {
            _recording = false;
            _session = null;
            _stopwatch = null;
            thread = _thread;
            _thread = null;
            _ready = null;
        }

        StopHookThread(thread);
    }

    private void HookThread()
    {
        _threadId = NativeMethods.GetCurrentThreadId();

        // 强制创建线程消息队列，确保 PostThreadMessage(WM_QUIT) 可靠。
        NativeMethods.PeekMessage(out _, IntPtr.Zero, 0, 0, 0);

        var module = NativeMethods.GetModuleHandle(null);
        _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WhMouseLl, _mouseProc!, module, 0);
        _keyboardHook = NativeMethods.SetWindowsHookEx(NativeMethods.WhKeyboardLl, _keyboardProc!, module, 0);

        if (_mouseHook == IntPtr.Zero || _keyboardHook == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            _ready?.TrySetException(new Win32Exception(error, "SetWindowsHookEx 失败"));
            Unhook();
            return;
        }

        _ready?.TrySetResult(true);

        try
        {
            while (NativeMethods.GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessage(ref message);
            }
        }
        catch (Exception ex)
        {
            _logger?.Error("录制钩子消息循环异常。", ex);
        }
        finally
        {
            Unhook();
        }
    }

    private void Unhook()
    {
        if (_mouseHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }

        if (_keyboardHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
    }

    private void StopHookThread(Thread? thread)
    {
        if (thread is null)
        {
            return;
        }

        try
        {
            if (thread.IsAlive)
            {
                NativeMethods.PostThreadMessage(_threadId, NativeMethods.WmQuit, IntPtr.Zero, IntPtr.Zero);
                if (!thread.Join(TimeSpan.FromSeconds(3)))
                {
                    _logger?.Warn("录制钩子线程未在 3 秒内退出，已放弃等待。");
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.Error("停止录制钩子线程失败。", ex);
        }
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                RecordMouse(wParam, lParam);
            }
            catch
            {
                // 钩子回调绝不能抛异常，否则会破坏系统输入链。
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                RecordKeyboard(wParam, lParam);
            }
            catch
            {
                // 同上。
            }
        }

        return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private void RecordMouse(IntPtr wParam, IntPtr lParam)
    {
        RecordingSession? session;
        Stopwatch? stopwatch;

        lock (_gate)
        {
            session = _session;
            stopwatch = _stopwatch;
        }

        if (session is null || stopwatch is null)
        {
            return;
        }

        var data = Marshal.PtrToStructure<NativeMethods.MsllHookStruct>(lParam);
        if ((data.Flags & NativeMethods.LlmhfInjected) != 0)
        {
            return;
        }

        var offset = stopwatch.Elapsed.TotalMilliseconds;
        var message = (uint)(wParam.ToInt64() & 0xFFFF);
        var x = data.Point.X;
        var y = data.Point.Y;

        switch (message)
        {
            case NativeMethods.WmMouseMove:
                session.AddMouseMove(x, y, offset);
                break;
            case NativeMethods.WmLButtonDown:
                session.AddMouseButton(MouseButton.Left, true, x, y, offset);
                break;
            case NativeMethods.WmLButtonUp:
                session.AddMouseButton(MouseButton.Left, false, x, y, offset);
                break;
            case NativeMethods.WmRButtonDown:
                session.AddMouseButton(MouseButton.Right, true, x, y, offset);
                break;
            case NativeMethods.WmRButtonUp:
                session.AddMouseButton(MouseButton.Right, false, x, y, offset);
                break;
            case NativeMethods.WmMButtonDown:
                session.AddMouseButton(MouseButton.Middle, true, x, y, offset);
                break;
            case NativeMethods.WmMButtonUp:
                session.AddMouseButton(MouseButton.Middle, false, x, y, offset);
                break;
            case NativeMethods.WmXButtonDown:
            case NativeMethods.WmXButtonUp:
            {
                var button = ((data.MouseData >> 16) & 0xFFFF) == 2 ? MouseButton.X2 : MouseButton.X1;
                session.AddMouseButton(button, message == NativeMethods.WmXButtonDown, x, y, offset);
                break;
            }
            case NativeMethods.WmMouseWheel:
            {
                var delta = (short)((data.MouseData >> 16) & 0xFFFF);
                session.AddMouseWheel(delta, x, y, offset);
                break;
            }
        }
    }

    private void RecordKeyboard(IntPtr wParam, IntPtr lParam)
    {
        RecordingSession? session;
        Stopwatch? stopwatch;

        lock (_gate)
        {
            session = _session;
            stopwatch = _stopwatch;
        }

        if (session is null || stopwatch is null)
        {
            return;
        }

        var data = Marshal.PtrToStructure<NativeMethods.KbdllHookStruct>(lParam);
        if ((data.Flags & NativeMethods.LlkhfInjected) != 0)
        {
            return;
        }

        var message = (uint)(wParam.ToInt64() & 0xFFFF);
        var isDown = message is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown;
        var isUp = message is NativeMethods.WmKeyUp or NativeMethods.WmSysKeyUp;
        if (!isDown && !isUp)
        {
            return;
        }

        session.AddKey(
            isDown,
            (int)data.VkCode,
            (int)data.ScanCode,
            (data.Flags & NativeMethods.LlkhfExtended) != 0,
            stopwatch.Elapsed.TotalMilliseconds);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(LowLevelInputRecorder));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            Abort();
        }
        catch
        {
            // 退出路径不抛异常。
        }
    }
}
