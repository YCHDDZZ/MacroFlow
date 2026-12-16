using MacroFlow.Core.Models;

namespace MacroFlow.Core.Logging;

/// <summary>一条结构化日志。</summary>
public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Message, string? ExceptionText = null)
{
    public string LevelText => Level switch
    {
        LogLevel.Debug => "DEBUG",
        LogLevel.Info => "INFO",
        LogLevel.Warn => "WARN",
        LogLevel.Error => "ERROR",
        _ => "INFO"
    };

    public string TimestampText => Timestamp.ToString("HH:mm:ss.fff");

    public string Format()
    {
        var text = $"{TimestampText} [{LevelText}] {Message}";
        return string.IsNullOrWhiteSpace(ExceptionText) ? text : $"{text}{Environment.NewLine}{ExceptionText}";
    }
}
