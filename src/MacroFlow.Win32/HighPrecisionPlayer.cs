using System.Diagnostics;
using System.Runtime.InteropServices;
using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Models;

namespace MacroFlow.Win32;

/// <summary>
/// 高精度 SendInput 回放器。回放运行在独立线程，使用 Stopwatch 计时，
/// 支持暂停/恢复与强制按键安全复位。
/// </summary>
public sealed class HighPrecisionPlayer : IInputPlayer, IDisposable
{
    private static readonly int InputSize = Marshal.SizeOf<NativeMethods.Input>();

    private readonly IAppLogger? _logger;
    private readonly object _sendGate = new();
    private readonly ManualResetEventSlim _pauseGate = new(true);
    private readonly Dictionary<int, KeyState> _pressedKeys = new();
    private readonly HashSet<MouseButton> _pressedButtons = new();

    private int _playingFlag;
    private volatile bool _disposed;
    private bool _sendErrorLogged;

    public HighPrecisionPlayer(IAppLogger? logger = null)
    {
        _logger = logger;
    }

    public bool IsPlaying => Volatile.Read(ref _playingFlag) == 1;

    public Task PlayAsync(MacroRecording macro, PlaybackOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(macro);
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(HighPrecisionPlayer));
        }

        if (Interlocked.CompareExchange(ref _playingFlag, 1, 0) != 0)
        {
            throw new InvalidOperationException("回放器正在执行另一段宏。");
        }

        var speed = options.Speed <= 0 ? 1.0 : Math.Clamp(options.Speed, 0.05, 50.0);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                PlayCore(macro, speed, cancellationToken);
                completion.TrySetResult(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                completion.TrySetCanceled(cancellationToken);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
            finally
            {
                ResetInputState();
                _pauseGate.Set();
                Volatile.Write(ref _playingFlag, 0);
            }
        })
        {
            IsBackground = true,
            Name = "MacroFlow.Playback",
            Priority = ThreadPriority.AboveNormal
        };

        thread.Start();
        return completion.Task;
    }

    private void PlayCore(MacroRecording macro, double speed, CancellationToken cancellationToken)
    {
        _sendErrorLogged = false;
        _pauseGate.Set();

        var stopwatch = Stopwatch.StartNew();
        var timeShiftMs = 0.0;

        foreach (var macroEvent in macro.Events)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!_pauseGate.IsSet)
            {
                var pausedAt = stopwatch.Elapsed.TotalMilliseconds;
                _pauseGate.Wait(cancellationToken);
                timeShiftMs += stopwatch.Elapsed.TotalMilliseconds - pausedAt;
            }

            var target = macroEvent.OffsetMs / speed + timeShiftMs;

            while (!WaitUntil(stopwatch, target, cancellationToken))
            {
                var pausedAt = stopwatch.Elapsed.TotalMilliseconds;
                _pauseGate.Wait(cancellationToken);
                timeShiftMs += stopwatch.Elapsed.TotalMilliseconds - pausedAt;
                target = macroEvent.OffsetMs / speed + timeShiftMs;
            }

            while (!SendEvent(macroEvent))
            {
                var pausedAt = stopwatch.Elapsed.TotalMilliseconds;
                _pauseGate.Wait(cancellationToken);
                timeShiftMs += stopwatch.Elapsed.TotalMilliseconds - pausedAt;
            }
        }
    }

    private bool WaitUntil(Stopwatch stopwatch, double targetMs, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!_pauseGate.IsSet)
            {
                return false;
            }

            var remaining = targetMs - stopwatch.Elapsed.TotalMilliseconds;
            if (remaining <= 0)
            {
                return true;
            }

            if (remaining > 3)
            {
                Thread.Sleep((int)Math.Min(10, Math.Max(1, remaining - 1)));
            }
            else
            {
                Thread.SpinWait(150);
            }
        }
    }

    public void Pause()
    {
        _pauseGate.Reset();
        ResetInputState();
    }

    public void Resume()
    {
        _pauseGate.Set();
    }

    public void ResetInputState()
    {
        lock (_sendGate)
        {
            foreach (var pair in _pressedKeys.ToArray())
            {
                var key = pair.Value;
                SendKeyCore(key.VirtualKey, key.ScanCode, key.Extended, isDown: false);
            }

            _pressedKeys.Clear();

            foreach (var button in _pressedButtons.ToArray())
            {
                SendMouseButtonCore(button, isDown: false);
            }

            _pressedButtons.Clear();
        }
    }

    private bool SendEvent(MacroEvent macroEvent)
    {
        lock (_sendGate)
        {
            // 暂停瞬间不再注入新事件，避免“按下后立刻暂停”造成按键粘连。
            if (!_pauseGate.IsSet)
            {
                return false;
            }

            switch (macroEvent.Type)
            {
                case MacroEventType.MouseMove:
                    SendMouseMove(macroEvent.X, macroEvent.Y);
                    break;

                case MacroEventType.MouseDown:
                    SendMouseMove(macroEvent.X, macroEvent.Y);
                    SendMouseButton(macroEvent.Button, true);
                    break;

                case MacroEventType.MouseUp:
                    SendMouseMove(macroEvent.X, macroEvent.Y);
                    SendMouseButton(macroEvent.Button, false);
                    break;

                case MacroEventType.MouseWheel:
                    SendMouseMove(macroEvent.X, macroEvent.Y);
                    SendMouseWheel(macroEvent.WheelDelta);
                    break;

                case MacroEventType.KeyDown:
                    SendKey(macroEvent.VkCode, macroEvent.ScanCode, macroEvent.IsExtended, true);
                    break;

                case MacroEventType.KeyUp:
                    SendKey(macroEvent.VkCode, macroEvent.ScanCode, macroEvent.IsExtended, false);
                    break;
            }

            return true;
        }
    }

    private void SendMouseMove(int normalizedX, int normalizedY)
    {
        var input = new NativeMethods.Input
        {
            Type = NativeMethods.InputMouse,
            Data = new NativeMethods.InputUnion
            {
                Mouse = new NativeMethods.MouseInput
                {
                    Dx = Math.Clamp(normalizedX, 0, 65535),
                    Dy = Math.Clamp(normalizedY, 0, 65535),
                    Flags = NativeMethods.MouseeventfMove
                        | NativeMethods.MouseeventfAbsolute
                        | NativeMethods.MouseeventfVirtualdesk
                }
            }
        };

        SendInputs(new[] { input });
    }

    private void SendMouseButton(MouseButton button, bool isDown)
    {
        if (button == MouseButton.None)
        {
            return;
        }

        lock (_sendGate)
        {
            SendMouseButtonCore(button, isDown);
            if (isDown)
            {
                _pressedButtons.Add(button);
            }
            else
            {
                _pressedButtons.Remove(button);
            }
        }
    }

    private void SendMouseButtonCore(MouseButton button, bool isDown)
    {
        uint flag;
        uint data = 0;

        switch (button)
        {
            case MouseButton.Left:
                flag = isDown ? NativeMethods.MouseeventfLeftdown : NativeMethods.MouseeventfLeftup;
                break;
            case MouseButton.Right:
                flag = isDown ? NativeMethods.MouseeventfRightdown : NativeMethods.MouseeventfRightup;
                break;
            case MouseButton.Middle:
                flag = isDown ? NativeMethods.MouseeventfMiddledown : NativeMethods.MouseeventfMiddleup;
                break;
            case MouseButton.X1:
                flag = isDown ? NativeMethods.MouseeventfXdown : NativeMethods.MouseeventfXup;
                data = 1;
                break;
            case MouseButton.X2:
                flag = isDown ? NativeMethods.MouseeventfXdown : NativeMethods.MouseeventfXup;
                data = 2;
                break;
            default:
                return;
        }

        var input = new NativeMethods.Input
        {
            Type = NativeMethods.InputMouse,
            Data = new NativeMethods.InputUnion
            {
                Mouse = new NativeMethods.MouseInput
                {
                    MouseData = data,
                    Flags = flag
                }
            }
        };

        SendInputs(new[] { input });
    }

    private void SendMouseWheel(int delta)
    {
        if (delta == 0)
        {
            return;
        }

        var input = new NativeMethods.Input
        {
            Type = NativeMethods.InputMouse,
            Data = new NativeMethods.InputUnion
            {
                Mouse = new NativeMethods.MouseInput
                {
                    MouseData = unchecked((uint)delta),
                    Flags = NativeMethods.MouseeventfWheel
                }
            }
        };

        SendInputs(new[] { input });
    }

    private void SendKey(int virtualKey, int scanCode, bool extended, bool isDown)
    {
        if (virtualKey == 0 && scanCode == 0)
        {
            return;
        }

        lock (_sendGate)
        {
            SendKeyCore(virtualKey, scanCode, extended, isDown);

            if (isDown)
            {
                var identity = (virtualKey << 16) ^ (scanCode & 0xFFFF) ^ (extended ? 0x40000000 : 0);
                _pressedKeys[identity] = new KeyState(
                    (ushort)Math.Clamp(virtualKey, 0, 0xFFFF),
                    (ushort)Math.Clamp(scanCode, 0, 0xFFFF),
                    extended);
            }
            else if (virtualKey != 0)
            {
                var identity = (virtualKey << 16) ^ (scanCode & 0xFFFF) ^ (extended ? 0x40000000 : 0);
                _pressedKeys.Remove(identity);
            }
        }
    }

    private void SendKeyCore(int virtualKey, int scanCode, bool extended, bool isDown)
    {
        var flags = 0u;
        if (isDown == false)
        {
            flags |= NativeMethods.KeyeventfKeyup;
        }

        if (extended)
        {
            flags |= NativeMethods.KeyeventfExtendedkey;
        }

        var vk = (ushort)Math.Clamp(virtualKey, 0, 0xFFFF);
        var scan = (ushort)Math.Clamp(scanCode, 0, 0xFFFF);
        if (vk == 0 && scan != 0)
        {
            flags |= NativeMethods.KeyeventfScancode;
        }

        var input = new NativeMethods.Input
        {
            Type = NativeMethods.InputKeyboard,
            Data = new NativeMethods.InputUnion
            {
                Keyboard = new NativeMethods.KeyboardInput
                {
                    VirtualKey = vk,
                    ScanCode = scan,
                    Flags = flags
                }
            }
        };

        SendInputs(new[] { input });
    }

    private void SendInputs(NativeMethods.Input[] inputs)
    {
        var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, InputSize);
        if (sent != inputs.Length && !_sendErrorLogged)
        {
            _sendErrorLogged = true;
            _logger?.Warn($"SendInput 仅成功注入 {sent}/{inputs.Length} 个事件，Win32 错误码 {Marshal.GetLastWin32Error()}。");
        }
    }

    private readonly record struct KeyState(ushort VirtualKey, ushort ScanCode, bool Extended);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pauseGate.Set();
        ResetInputState();
        _pauseGate.Dispose();
    }
}
