using System.Buffers.Binary;
using MacroFlow.Core.Models;

namespace MacroFlow.Core.Serialization;

/// <summary>
/// 旧版 TinyTask 1.77 .rec 只读导入器。
/// 文件无头，每条记录固定 20 字节小端：type, p1, p2, tickAbs, hwnd。
/// </summary>
public static class LegacyRecImporter
{
    public const int RecordSize = 20;

    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmMouseMove = 0x0200;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonDown = 0x0204;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmMButtonDown = 0x0207;
    private const uint WmMButtonUp = 0x0208;
    private const uint WmMouseWheel = 0x020A;
    private const uint WmXButtonDown = 0x020B;
    private const uint WmXButtonUp = 0x020C;

    /// <summary>
    /// 解析 .rec 字节数组。不会修改或复制源文件。
    /// </summary>
    /// <param name="data">完整文件字节。</param>
    /// <param name="name">导入后的宏名称。</param>
    /// <param name="bounds">录制时虚拟屏幕边界；默认 1920x1080。</param>
    public static MacroRecording Import(ReadOnlySpan<byte> data, string name, ScreenBounds? bounds = null)
    {
        if (data.Length == 0)
        {
            throw new InvalidDataException(".rec 文件为空。");
        }

        if (data.Length % RecordSize != 0)
        {
            throw new InvalidDataException(
                $".rec 文件长度 {data.Length} 字节，不是 {RecordSize} 字节记录的整数倍，文件可能已损坏。");
        }

        var screen = bounds ?? ScreenBounds.Default;
        var events = new List<MacroEvent>(data.Length / RecordSize);
        var firstTick = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, RecordSize)[12..16]);
        var lastOffset = 0.0;
        var createdAt = DateTimeOffset.Now;
        var recordCount = data.Length / RecordSize;

        for (var i = 0; i < recordCount; i++)
        {
            var record = data.Slice(i * RecordSize, RecordSize);
            var type = BinaryPrimitives.ReadUInt32LittleEndian(record[..4]);
            var p1 = BinaryPrimitives.ReadUInt32LittleEndian(record[4..8]);
            var p2 = BinaryPrimitives.ReadUInt32LittleEndian(record[8..12]);
            var tick = BinaryPrimitives.ReadUInt32LittleEndian(record[12..16]);

            // GetTickCount 为 32 位；无符号差值可自然处理约 49.7 天的回绕。
            var offset = unchecked(tick - firstTick);
            var offsetMs = (double)offset;
            if (offsetMs < lastOffset)
            {
                offsetMs = lastOffset;
            }

            lastOffset = offsetMs;

            switch (type)
            {
                case WmKeyDown:
                case WmKeyUp:
                {
                    var vk = (int)(p1 & 0xFF);
                    var scan = (int)((p1 >> 8) & 0xFF);
                    if (scan == 0)
                    {
                        scan = (int)(p2 & 0xFF);
                    }

                    events.Add(new MacroEvent
                    {
                        Type = type == WmKeyDown ? MacroEventType.KeyDown : MacroEventType.KeyUp,
                        OffsetMs = offsetMs,
                        VkCode = vk,
                        ScanCode = scan,
                        IsExtended = IsExtendedKey(vk),
                        ScreenX = -1,
                        ScreenY = -1
                    });
                    break;
                }

                case WmMouseMove:
                case WmLButtonDown:
                case WmLButtonUp:
                case WmRButtonDown:
                case WmRButtonUp:
                case WmMButtonDown:
                case WmMButtonUp:
                case WmXButtonDown:
                case WmXButtonUp:
                {
                    var (x, y) = ReadPoint(p1, p2);
                    var (eventType, button) = type switch
                    {
                        WmMouseMove => (MacroEventType.MouseMove, MouseButton.None),
                        WmLButtonDown => (MacroEventType.MouseDown, MouseButton.Left),
                        WmLButtonUp => (MacroEventType.MouseUp, MouseButton.Left),
                        WmRButtonDown => (MacroEventType.MouseDown, MouseButton.Right),
                        WmRButtonUp => (MacroEventType.MouseUp, MouseButton.Right),
                        WmMButtonDown => (MacroEventType.MouseDown, MouseButton.Middle),
                        WmMButtonUp => (MacroEventType.MouseUp, MouseButton.Middle),
                        WmXButtonDown => (MacroEventType.MouseDown, ReadXButton(p2)),
                        _ => (MacroEventType.MouseUp, ReadXButton(p2))
                    };

                    events.Add(new MacroEvent
                    {
                        Type = eventType,
                        OffsetMs = offsetMs,
                        X = screen.NormalizeX(x),
                        Y = screen.NormalizeY(y),
                        ScreenX = x,
                        ScreenY = y,
                        Button = button
                    });
                    break;
                }

                case WmMouseWheel:
                {
                    var delta = (short)((p1 >> 16) & 0xFFFF);
                    if (delta == 0)
                    {
                        delta = (short)(p1 & 0xFFFF);
                    }

                    var (x, y) = ReadPoint(p1, p2);
                    events.Add(new MacroEvent
                    {
                        Type = MacroEventType.MouseWheel,
                        OffsetMs = offsetMs,
                        WheelDelta = delta,
                        X = screen.NormalizeX(x),
                        Y = screen.NormalizeY(y),
                        ScreenX = x,
                        ScreenY = y
                    });
                    break;
                }

                default:
                    // 未知消息直接忽略，保持解析健壮。
                    break;
            }
        }

        return new MacroRecording
        {
            Name = string.IsNullOrWhiteSpace(name) ? "导入宏" : name.Trim(),
            CreatedAt = createdAt,
            ScreenWidth = screen.Width,
            ScreenHeight = screen.Height,
            Events = Array.AsReadOnly(events.ToArray())
        };
    }

    /// <summary>构造一条 .rec 记录（供测试与工具复用）。</summary>
    public static void WriteRecord(Span<byte> destination, uint type, uint p1, uint p2, uint tick, uint hwnd = 0)
    {
        if (destination.Length < RecordSize)
        {
            throw new ArgumentException($"目标缓冲区至少需要 {RecordSize} 字节。", nameof(destination));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination[..4], type);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..8], p1);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[8..12], p2);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[12..16], tick);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[16..20], hwnd);
    }

    private static (int X, int Y) ReadPoint(uint p1, uint p2)
    {
        // TinyTask 通常分别保存 x / y；少数变体把 lParam 打包在 p2。
        if (p2 <= 0xFFFF)
        {
            return (unchecked((int)p1), (int)p2);
        }

        return ((short)(p2 & 0xFFFF), (short)((p2 >> 16) & 0xFFFF));
    }

    private static MouseButton ReadXButton(uint p2)
    {
        var data = (int)((p2 >> 16) & 0xFFFF);
        return data == 2 ? MouseButton.X2 : MouseButton.X1;
    }

    private static bool IsExtendedKey(int vk)
    {
        return vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28
            or 0x2C or 0x2D or 0x2E or 0x90 or 0x91
            or 0xA3 or 0xA5; // 右 Ctrl / 右 Alt
    }
}
