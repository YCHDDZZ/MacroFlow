using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Serialization;

namespace MacroFlow.Core.Models;

/// <summary>
/// 一个定时批次。批次之间按集合顺序形成时间链，可跨零点顺延。
/// </summary>
public sealed class BatchSlot : ObservableModel
{
    private string _name = "批次";
    private bool _isEnabled = true;
    private BatchTriggerMode _triggerMode = BatchTriggerMode.DailyTime;
    private DateTimeOffset _oneTimeAt = DateTimeOffset.Now.Date.AddDays(1).AddHours(9);
    private TimeSpan _dailyTime = new(23, 30, 0);
    private TimeSpan _delayAfterPrevious = TimeSpan.FromMinutes(5);
    private BatchRepeatPolicy _repeatPolicy = BatchRepeatPolicy.Once;
    private int _repeatCount = 1;
    private TimeSpan _cooldownBetweenRounds = TimeSpan.Zero;
    private string _statusText = "待命";
    private string _nextRunText = "—";

    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, string.IsNullOrWhiteSpace(value) ? "批次" : value.Trim());
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                RaisePropertyChanged(nameof(IsEffectivelyEnabled));
            }
        }
    }

    public BatchTriggerMode TriggerMode
    {
        get => _triggerMode;
        set
        {
            if (SetProperty(ref _triggerMode, value))
            {
                RaisePropertyChanged(nameof(TriggerSummary));
                RaisePropertyChanged(nameof(IsOneTime));
                RaisePropertyChanged(nameof(IsDaily));
                RaisePropertyChanged(nameof(IsDelay));
            }
        }
    }

    /// <summary>单次定时的绝对时刻（日期 + 时:分:秒）。</summary>
    public DateTimeOffset OneTimeAt
    {
        get => _oneTimeAt;
        set
        {
            if (SetProperty(ref _oneTimeAt, value))
            {
                RaisePropertyChanged(nameof(TriggerSummary));
            }
        }
    }

    /// <summary>每日定时时刻。</summary>
    public TimeSpan DailyTime
    {
        get => _dailyTime;
        set
        {
            if (SetProperty(ref _dailyTime, value))
            {
                RaisePropertyChanged(nameof(TriggerSummary));
            }
        }
    }

    /// <summary>上一批次完成后的顺延等待。</summary>
    public TimeSpan DelayAfterPrevious
    {
        get => _delayAfterPrevious;
        set
        {
            var normalized = value < TimeSpan.Zero ? TimeSpan.Zero : value;
            if (SetProperty(ref _delayAfterPrevious, normalized))
            {
                RaisePropertyChanged(nameof(TriggerSummary));
            }
        }
    }

    public BatchRepeatPolicy RepeatPolicy
    {
        get => _repeatPolicy;
        set
        {
            if (SetProperty(ref _repeatPolicy, value))
            {
                RaisePropertyChanged(nameof(RepeatSummary));
                RaisePropertyChanged(nameof(IsRepeatN));
            }
        }
    }

    public int RepeatCount
    {
        get => _repeatCount;
        set
        {
            var normalized = Math.Clamp(value, 1, 100000);
            if (SetProperty(ref _repeatCount, normalized))
            {
                RaisePropertyChanged(nameof(RepeatSummary));
            }
        }
    }

    /// <summary>轮与轮之间的冷却。</summary>
    public TimeSpan CooldownBetweenRounds
    {
        get => _cooldownBetweenRounds;
        set
        {
            var normalized = value < TimeSpan.Zero ? TimeSpan.Zero : value;
            if (SetProperty(ref _cooldownBetweenRounds, normalized))
            {
                RaisePropertyChanged(nameof(RoundCooldownDisplay));
            }
        }
    }

    public ObservableCollection<QueueItem> Items { get; set; } = new();

    /// <summary>运行时状态文案（不持久化）。</summary>
    [JsonIgnore]
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// <summary>运行时下一执行时刻文案（不持久化）。</summary>
    [JsonIgnore]
    public string NextRunText
    {
        get => _nextRunText;
        set => SetProperty(ref _nextRunText, value);
    }

    [JsonIgnore]
    public bool IsEffectivelyEnabled => IsEnabled;

    [JsonIgnore]
    public bool IsOneTime => TriggerMode == BatchTriggerMode.OneTime;

    [JsonIgnore]
    public bool IsDaily => TriggerMode == BatchTriggerMode.DailyTime;

    [JsonIgnore]
    public bool IsDelay => TriggerMode == BatchTriggerMode.DelayAfterPrevious;

    [JsonIgnore]
    public bool IsRepeatN => RepeatPolicy == BatchRepeatPolicy.RepeatN;

    [JsonIgnore]
    public string TriggerSummary => TriggerMode switch
    {
        BatchTriggerMode.OneTime => $"单次 {OneTimeAt:MM-dd HH:mm:ss}",
        BatchTriggerMode.DailyTime => $"每日 {FormatTime(DailyTime)}",
        BatchTriggerMode.DelayAfterPrevious => $"顺延 {FormatDuration(DelayAfterPrevious)}",
        _ => "未配置"
    };

    [JsonIgnore]
    public string DailyTimeText
    {
        get => FormatTime(DailyTime);
        set
        {
            if (TryParseClock(value, out var time))
            {
                DailyTime = time;
            }
            else
            {
                RaisePropertyChanged(nameof(DailyTimeText));
            }
        }
    }

    [JsonIgnore]
    public string DelayText
    {
        get => FormatDuration(DelayAfterPrevious);
        set
        {
            if (TryParseClock(value, out var time))
            {
                DelayAfterPrevious = time;
            }
            else
            {
                RaisePropertyChanged(nameof(DelayText));
            }
        }
    }

    [JsonIgnore]
    public string RoundCooldownText
    {
        get => FormatDuration(CooldownBetweenRounds);
        set
        {
            if (TryParseClock(value, out var time))
            {
                CooldownBetweenRounds = time;
            }
            else
            {
                RaisePropertyChanged(nameof(RoundCooldownText));
            }
        }
    }

    [JsonIgnore]
    public DateTime OneTimeDate
    {
        get => OneTimeAt.LocalDateTime.Date;
        set
        {
            var time = OneTimeAt.LocalDateTime.TimeOfDay;
            OneTimeAt = new DateTimeOffset(value.Date.Add(time), OneTimeAt.Offset);
            RaisePropertyChanged(nameof(OneTimeTimeText));
        }
    }

    [JsonIgnore]
    public string OneTimeTimeText
    {
        get => OneTimeAt.ToString("HH:mm:ss");
        set
        {
            if (TryParseClock(value, out var time))
            {
                OneTimeAt = new DateTimeOffset(OneTimeAt.LocalDateTime.Date.Add(time), OneTimeAt.Offset);
            }
            else
            {
                RaisePropertyChanged(nameof(OneTimeTimeText));
            }
        }
    }

    [JsonIgnore]
    public string RepeatSummary => RepeatPolicy switch
    {
        BatchRepeatPolicy.Once => "单轮",
        BatchRepeatPolicy.RepeatN => $"{RepeatCount} 轮",
        BatchRepeatPolicy.Loop => "循环",
        _ => "单轮"
    };

    [JsonIgnore]
    public string RoundCooldownDisplay => FormatDuration(CooldownBetweenRounds);

    [JsonIgnore]
    public int EnabledItemCount => Items.Count(i => i.IsEnabled);

    [JsonIgnore]
    public string ItemCountDisplay => $"{EnabledItemCount}/{Items.Count} 项";

    public static BatchSlot CreateDefault(int index)
    {
        return new BatchSlot
        {
            Name = $"批次 {index}",
            TriggerMode = BatchTriggerMode.DailyTime,
            DailyTime = new TimeSpan(23, 30, 0),
            RepeatPolicy = BatchRepeatPolicy.Once
        };
    }

    public static string FormatTime(TimeSpan time)
    {
        return $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
    }

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return "00:00";
        }

        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    public static bool TryParseClock(string? text, out TimeSpan value)
    {
        value = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        text = text.Trim();
        if (TimeSpan.TryParseExact(text, new[] { @"hh\:mm\:ss", @"h\:mm\:ss", @"mm\:ss", @"m\:ss", @"hh\:mm", @"h\:mm" },
                CultureInfo.InvariantCulture, out value))
        {
            if (value < TimeSpan.Zero)
            {
                value = TimeSpan.Zero;
            }

            return true;
        }

        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
        {
            value = TimeSpan.FromSeconds(seconds);
            return true;
        }

        return false;
    }

    public void NotifyItemsChanged()
    {
        RaisePropertyChanged(nameof(EnabledItemCount));
        RaisePropertyChanged(nameof(ItemCountDisplay));
    }
}
