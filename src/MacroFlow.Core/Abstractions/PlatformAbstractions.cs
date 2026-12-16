using MacroFlow.Core.Models;

namespace MacroFlow.Core.Abstractions;

/// <summary>可注入时钟，便于调度器在测试中使用虚拟时间。</summary>
public interface IClock
{
    DateTimeOffset Now { get; }

    Task Delay(TimeSpan delay, CancellationToken cancellationToken);
}

/// <summary>系统时钟实现。</summary>
public sealed class SystemClock : IClock
{
    public static SystemClock Instance { get; } = new();

    public DateTimeOffset Now => DateTimeOffset.Now;

    public Task Delay(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay <= TimeSpan.Zero)
        {
            return Task.CompletedTask;
        }

        return Task.Delay(delay, cancellationToken);
    }
}

/// <summary>全局紧急停止热键监听。</summary>
public interface IGlobalHotkeyService : IDisposable
{
    /// <summary>仅在调度/回放活动时吞掉热键；空闲态放行。</summary>
    bool IsArmed { get; set; }

    HotkeyDefinition StopHotkey { get; }

    event EventHandler? StopRequested;

    void Start();

    void UpdateStopHotkey(string hotkeyText);
}

/// <summary>系统电源保活。</summary>
public interface IPowerManager
{
    bool IsKeepingAwake { get; }

    /// <summary>true 时保持系统唤醒；false 立即恢复默认电源策略。</summary>
    void SetKeepAwake(bool enabled);
}

/// <summary>无文件状态存储（实现为 HKCU 注册表）。</summary>
public interface IStateStorage
{
    bool HasValue { get; }

    byte[]? Load();

    void Save(byte[] data);

    void Clear();
}

/// <summary>外部宏文件加载（只读；由 Win32/App 层实现）。</summary>
public interface IExternalMacroLoader
{
    MacroRecording Load(string filePath);
}
