using MacroFlow.Core.Models;

namespace MacroFlow.Core.Services;

/// <summary>
/// 一次录制的内存事件收集器。包含鼠标移动降噪与点击落点补偿，
/// 完成后生成全新不可变 <see cref="MacroRecording"/>，不接触磁盘。
/// </summary>
public sealed class RecordingSession
{
    private readonly object _gate = new();
    private readonly List<MacroEvent> _events = new();
    private readonly ScreenBounds _bounds;
    private readonly RecordingOptions _options;

    private bool _hasLastMove;
    private int _lastScreenX;
    private int _lastScreenY;
    private double _lastMoveOffsetMs;
    private double _lastOffsetMs;
    private bool _completed;

    public RecordingSession(ScreenBounds bounds, RecordingOptions? options = null)
    {
        _bounds = bounds ?? throw new ArgumentNullException(nameof(bounds));
        _options = options ?? RecordingOptions.Default;
    }

    public ScreenBounds Bounds => _bounds;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _events.Count;
            }
        }
    }

    public void AddMouseMove(int screenX, int screenY, double offsetMs)
    {
        lock (_gate)
        {
            ThrowIfCompleted();
            var offset = NormalizeOffset(offsetMs);

            if (_hasLastMove)
            {
                var deltaTime = offset - _lastMoveOffsetMs;
                if (deltaTime < _options.MinMoveIntervalMs)
                {
                    return;
                }

                var dx = screenX - _lastScreenX;
                var dy = screenY - _lastScreenY;
                var threshold = _options.MovePixelThreshold;
                if (dx * dx + dy * dy < threshold * threshold)
                {
                    return;
                }
            }

            AppendMove(screenX, screenY, offset);
        }
    }

    public void AddMouseButton(MouseButton button, bool isDown, int screenX, int screenY, double offsetMs)
    {
        lock (_gate)
        {
            ThrowIfCompleted();
            var offset = NormalizeOffset(offsetMs);

            // 点击/抬起的精确落点必须保留，必要时补一条移动事件。
            if (!_hasLastMove || _lastScreenX != screenX || _lastScreenY != screenY)
            {
                AppendMove(screenX, screenY, offset);
            }

            _events.Add(new MacroEvent
            {
                Type = isDown ? MacroEventType.MouseDown : MacroEventType.MouseUp,
                OffsetMs = offset,
                X = _bounds.NormalizeX(screenX),
                Y = _bounds.NormalizeY(screenY),
                ScreenX = screenX,
                ScreenY = screenY,
                Button = button
            });
        }
    }

    public void AddMouseWheel(int delta, int screenX, int screenY, double offsetMs)
    {
        lock (_gate)
        {
            ThrowIfCompleted();
            var offset = NormalizeOffset(offsetMs);
            _events.Add(new MacroEvent
            {
                Type = MacroEventType.MouseWheel,
                OffsetMs = offset,
                X = _bounds.NormalizeX(screenX),
                Y = _bounds.NormalizeY(screenY),
                ScreenX = screenX,
                ScreenY = screenY,
                WheelDelta = delta
            });
        }
    }

    public void AddKey(bool isDown, int virtualKey, int scanCode, bool isExtended, double offsetMs)
    {
        lock (_gate)
        {
            ThrowIfCompleted();
            var offset = NormalizeOffset(offsetMs);
            _events.Add(new MacroEvent
            {
                Type = isDown ? MacroEventType.KeyDown : MacroEventType.KeyUp,
                OffsetMs = offset,
                VkCode = virtualKey,
                ScanCode = scanCode,
                IsExtended = isExtended,
                ScreenX = -1,
                ScreenY = -1
            });
        }
    }

    public MacroRecording Complete(string name, DateTimeOffset? createdAt = null, double trimTailMs = 0)
    {
        lock (_gate)
        {
            ThrowIfCompleted();
            _completed = true;

            var snapshot = _events.ToArray();
            // 停止录制本身就是一次点击，会落进事件末尾；丢弃结尾这段时间，
            // 避免回放时把程序自己的「录制 / 停止」按钮再点一遍。
            if (trimTailMs > 0 && snapshot.Length > 0)
            {
                var cutoff = snapshot[^1].OffsetMs - trimTailMs;
                var kept = snapshot.Where(e => e.OffsetMs <= cutoff).ToArray();
                if (kept.Length > 0)
                {
                    snapshot = kept;
                }
            }

            var width = _bounds.Width > 0 ? _bounds.Width : 1920;
            var height = _bounds.Height > 0 ? _bounds.Height : 1080;

            return new MacroRecording
            {
                Name = string.IsNullOrWhiteSpace(name) ? "宏" : name.Trim(),
                CreatedAt = createdAt ?? DateTimeOffset.Now,
                ScreenWidth = width,
                ScreenHeight = height,
                Events = Array.AsReadOnly(snapshot)
            };
        }
    }

    private void AppendMove(int screenX, int screenY, double offset)
    {
        _events.Add(new MacroEvent
        {
            Type = MacroEventType.MouseMove,
            OffsetMs = offset,
            X = _bounds.NormalizeX(screenX),
            Y = _bounds.NormalizeY(screenY),
            ScreenX = screenX,
            ScreenY = screenY
        });

        _hasLastMove = true;
        _lastScreenX = screenX;
        _lastScreenY = screenY;
        _lastMoveOffsetMs = offset;
    }

    private double NormalizeOffset(double offsetMs)
    {
        if (double.IsNaN(offsetMs) || double.IsInfinity(offsetMs) || offsetMs < 0)
        {
            offsetMs = 0;
        }

        if (offsetMs < _lastOffsetMs)
        {
            offsetMs = _lastOffsetMs;
        }

        _lastOffsetMs = offsetMs;
        return offsetMs;
    }

    private void ThrowIfCompleted()
    {
        if (_completed)
        {
            throw new InvalidOperationException("该录制会话已经结束，不能继续写入事件。");
        }
    }
}
