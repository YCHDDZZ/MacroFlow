using System.Text.Json.Serialization;

namespace MacroFlow.Core.Models;

/// <summary>
/// 不可变的宏录像。每次录制都会产生全新实例，事件集合只读，绝不与其他录像共享。
/// </summary>
public sealed record MacroRecording
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "宏";

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;

    public int ScreenWidth { get; init; } = 1920;

    public int ScreenHeight { get; init; } = 1080;

    public IReadOnlyList<MacroEvent> Events { get; init; } = Array.Empty<MacroEvent>();

    [JsonIgnore]
    public int EventCount => Events.Count;

    [JsonIgnore]
    public bool IsEmpty => Events.Count == 0;

    [JsonIgnore]
    public double DurationMs => Events.Count == 0 ? 0 : Events.Max(e => e.OffsetMs);

    [JsonIgnore]
    public string DurationText
    {
        get
        {
            var span = TimeSpan.FromMilliseconds(DurationMs);
            return span.TotalHours >= 1
                ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
                : $"{span.Minutes:00}:{span.Seconds:00}.{span.Milliseconds / 100:0}";
        }
    }

    public MacroRecording WithName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            name = "宏";
        }

        return this with { Name = name.Trim() };
    }

    public MacroRecording WithEvents(IEnumerable<MacroEvent> events)
    {
        var list = events.ToArray();
        return this with { Events = Array.AsReadOnly(list) };
    }
}
