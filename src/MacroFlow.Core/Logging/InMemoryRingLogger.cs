using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Models;

namespace MacroFlow.Core.Logging;

/// <summary>
/// 线程安全的内存环形日志。默认保留最新 5000 条，实时推送 UI，从不自动写盘。
/// </summary>
public sealed class InMemoryRingLogger : IAppLogger
{
    private readonly object _gate = new();
    private readonly Queue<LogEntry> _entries;
    private readonly int _capacity;

    public InMemoryRingLogger(int capacity = 5000)
    {
        _capacity = Math.Max(1, capacity);
        _entries = new Queue<LogEntry>(Math.Min(_capacity, 256));
    }

    public int Capacity => _capacity;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public event EventHandler<LogEntry>? EntryAppended;

    public void Log(LogLevel level, string message, Exception? exception = null)
    {
        var entry = new LogEntry(
            DateTimeOffset.Now,
            level,
            message ?? string.Empty,
            exception?.ToString());

        lock (_gate)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > _capacity)
            {
                _entries.Dequeue();
            }
        }

        EntryAppended?.Invoke(this, entry);
    }

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    public string ExportText()
    {
        LogEntry[] items;
        lock (_gate)
        {
            items = _entries.ToArray();
        }

        return string.Join(Environment.NewLine, items.Select(e => e.Format()));
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }
}
