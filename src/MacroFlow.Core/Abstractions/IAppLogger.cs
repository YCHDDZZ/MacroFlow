using MacroFlow.Core.Logging;
using MacroFlow.Core.Models;

namespace MacroFlow.Core.Abstractions;

/// <summary>纯内存日志接口（不自动落盘）。</summary>
public interface IAppLogger
{
    int Capacity { get; }

    int Count { get; }

    event EventHandler<LogEntry>? EntryAppended;

    void Log(LogLevel level, string message, Exception? exception = null);

    IReadOnlyList<LogEntry> Snapshot();

    string ExportText();

    void Clear();
}

/// <summary>日志便捷扩展。</summary>
public static class AppLoggerExtensions
{
    public static void Info(this IAppLogger logger, string message)
    {
        logger.Log(LogLevel.Info, message);
    }

    public static void Warn(this IAppLogger logger, string message)
    {
        logger.Log(LogLevel.Warn, message);
    }

    public static void Error(this IAppLogger logger, string message, Exception? exception = null)
    {
        logger.Log(LogLevel.Error, message, exception);
    }

    public static void Debug(this IAppLogger logger, string message)
    {
        logger.Log(LogLevel.Debug, message);
    }
}
