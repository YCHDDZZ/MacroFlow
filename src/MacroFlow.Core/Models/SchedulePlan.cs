using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace MacroFlow.Core.Models;

/// <summary>
/// 完整方案：批次链、策略参数、内存宏库与运行偏好。可压缩后写入注册表。
/// </summary>
public sealed class SchedulePlan : ObservableModel
{
    public const int CurrentSchemaVersion = 1;

    private string _name = "夜间方案";
    private CatchUpPolicy _catchUpPolicy = CatchUpPolicy.CatchUpImmediately;
    private double _globalSpeed = 1.0;
    private TimeSpan? _globalStopTime = new(7, 30, 0);
    private bool _keepAwake = true;
    private bool _autoRemember = true;
    private bool _minimizeToTray = true;
    private bool _topmost;
    private int _moveMinIntervalMs = 8;
    private int _movePixelThreshold = 2;
    private string _stopHotkeyText = "Ctrl+Shift+Alt+P";
    private DateTimeOffset _updatedAt = DateTimeOffset.Now;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, string.IsNullOrWhiteSpace(value) ? "夜间方案" : value.Trim());
    }

    public ObservableCollection<BatchSlot> Batches { get; set; } = new();

    /// <summary>内存宏库（零磁盘文件）。</summary>
    public ObservableCollection<MacroRecording> MacroLibrary { get; set; } = new();

    public CatchUpPolicy CatchUpPolicy
    {
        get => _catchUpPolicy;
        set => SetProperty(ref _catchUpPolicy, value);
    }

    /// <summary>全局回放倍速。</summary>
    public double GlobalSpeed
    {
        get => _globalSpeed;
        set => SetProperty(ref _globalSpeed, Math.Clamp(value, 0.1, 20.0));
    }

    /// <summary>全局到点自动停止；null 表示不启用。</summary>
    public TimeSpan? GlobalStopTime
    {
        get => _globalStopTime;
        set => SetProperty(ref _globalStopTime, value);
    }

    public bool KeepAwake
    {
        get => _keepAwake;
        set => SetProperty(ref _keepAwake, value);
    }

    public bool AutoRemember
    {
        get => _autoRemember;
        set => SetProperty(ref _autoRemember, value);
    }

    public bool MinimizeToTray
    {
        get => _minimizeToTray;
        set => SetProperty(ref _minimizeToTray, value);
    }

    public bool Topmost
    {
        get => _topmost;
        set => SetProperty(ref _topmost, value);
    }

    /// <summary>鼠标移动最小采样间隔（毫秒）。</summary>
    public int MoveMinIntervalMs
    {
        get => _moveMinIntervalMs;
        set => SetProperty(ref _moveMinIntervalMs, Math.Clamp(value, 0, 200));
    }

    /// <summary>鼠标移动像素变化阈值。</summary>
    public int MovePixelThreshold
    {
        get => _movePixelThreshold;
        set => SetProperty(ref _movePixelThreshold, Math.Clamp(value, 0, 200));
    }

    /// <summary>紧急停止热键描述，如 Ctrl+Shift+Alt+P。Pause 键始终生效。</summary>
    public string StopHotkeyText
    {
        get => _stopHotkeyText;
        set => SetProperty(ref _stopHotkeyText, string.IsNullOrWhiteSpace(value) ? "Ctrl+Shift+Alt+P" : value.Trim());
    }

    public DateTimeOffset UpdatedAt
    {
        get => _updatedAt;
        set => SetProperty(ref _updatedAt, value);
    }

    [JsonIgnore]
    public int EnabledBatchCount => Batches.Count(b => b.IsEnabled);

    [JsonIgnore]
    public int TotalItemCount => Batches.Sum(b => b.Items.Count);

    [JsonIgnore]
    public int EnabledItemCount => Batches.Sum(b => b.Items.Count(i => i.IsEnabled));

    public BatchSlot? FindBatchByItem(QueueItem item)
    {
        return Batches.FirstOrDefault(b => b.Items.Contains(item));
    }

    public static SchedulePlan CreateDefault()
    {
        var plan = new SchedulePlan();
        plan.Batches.Add(BatchSlot.CreateDefault(1));
        return plan;
    }
}
