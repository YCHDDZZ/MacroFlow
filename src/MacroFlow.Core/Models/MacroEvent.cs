using System.Text.Json.Serialization;

namespace MacroFlow.Core.Models;

/// <summary>
/// 单个输入事件。坐标为虚拟桌面归一化坐标（0..65535），
/// 与 MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK 一一对应。
/// </summary>
public sealed record MacroEvent
{
    public MacroEventType Type { get; init; }

    /// <summary>相对录制起点的毫秒偏移。</summary>
    public double OffsetMs { get; init; }

    /// <summary>虚拟桌面归一化 X（0..65535）。</summary>
    public int X { get; init; }

    /// <summary>虚拟桌面归一化 Y（0..65535）。</summary>
    public int Y { get; init; }

    /// <summary>录制时刻的实际屏幕像素 X（仅用于展示/诊断）。</summary>
    public int ScreenX { get; init; }

    /// <summary>录制时刻的实际屏幕像素 Y（仅用于展示/诊断）。</summary>
    public int ScreenY { get; init; }

    /// <summary>滚轮增量（120 的整数倍）。</summary>
    public int WheelDelta { get; init; }

    public MouseButton Button { get; init; }

    /// <summary>虚拟键码。</summary>
    public int VkCode { get; init; }

    /// <summary>硬件扫描码。</summary>
    public int ScanCode { get; init; }

    /// <summary>是否为扩展键（如右 Ctrl、方向键）。</summary>
    public bool IsExtended { get; init; }

    [JsonIgnore]
    public bool IsKeyboard => Type is MacroEventType.KeyDown or MacroEventType.KeyUp;

    [JsonIgnore]
    public bool IsMouseButton => Type is MacroEventType.MouseDown or MacroEventType.MouseUp;

    public override string ToString()
    {
        return Type switch
        {
            MacroEventType.MouseMove => $"Move({X},{Y}) @{OffsetMs:0}ms",
            MacroEventType.MouseDown => $"{Button}Down({X},{Y}) @{OffsetMs:0}ms",
            MacroEventType.MouseUp => $"{Button}Up({X},{Y}) @{OffsetMs:0}ms",
            MacroEventType.MouseWheel => $"Wheel({WheelDelta}) @{OffsetMs:0}ms",
            MacroEventType.KeyDown => $"KeyDown(vk={VkCode},sc={ScanCode}) @{OffsetMs:0}ms",
            MacroEventType.KeyUp => $"KeyUp(vk={VkCode},sc={ScanCode}) @{OffsetMs:0}ms",
            _ => $"Event({Type}) @{OffsetMs:0}ms"
        };
    }
}
