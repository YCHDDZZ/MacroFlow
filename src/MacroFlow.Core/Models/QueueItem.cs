using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MacroFlow.Core.Models;

/// <summary>
/// 批次队列中的一项宏任务。可引用内存宏（内联数据）或外部 .mflow.json / .rec 文件。
/// </summary>
public sealed class QueueItem : ObservableModel
{
    private static readonly Regex CooldownPattern = new(
        @"^(?:(?<m>\d+)\s*分)?\s*(?:(?<s>\d+)\s*秒)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private bool _isEnabled = true;
    private string _macroName = "宏";
    private MacroSourceKind _sourceKind = MacroSourceKind.Memory;
    private Guid? _macroId;
    private string? _filePath;
    private int _repeatCount = 1;
    private TimeSpan _cooldownAfter = TimeSpan.Zero;
    private double? _speedOverride;
    private MacroRecording? _inlineMacro;
    private string _status = "待执行";
    private double _lastDurationMs;
    private int _order;

    public Guid Id { get; set; } = Guid.NewGuid();

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                RaisePropertyChanged(nameof(Status));
            }
        }
    }

    public string MacroName
    {
        get => _macroName;
        set => SetProperty(ref _macroName, string.IsNullOrWhiteSpace(value) ? "宏" : value.Trim());
    }

    public MacroSourceKind SourceKind
    {
        get => _sourceKind;
        set
        {
            if (SetProperty(ref _sourceKind, value))
            {
                RaisePropertyChanged(nameof(SourceDisplay));
                RaisePropertyChanged(nameof(FilePathDisplay));
                RaisePropertyChanged(nameof(Status));
            }
        }
    }

    public Guid? MacroId
    {
        get => _macroId;
        set => SetProperty(ref _macroId, value);
    }

    /// <summary>外部宏文件完整路径（支持中文与长路径）。</summary>
    public string? FilePath
    {
        get => _filePath;
        set
        {
            if (SetProperty(ref _filePath, value))
            {
                RaisePropertyChanged(nameof(FilePathDisplay));
                RaisePropertyChanged(nameof(Status));
            }
        }
    }

    /// <summary>单项重复次数（&gt;= 1）。</summary>
    public int RepeatCount
    {
        get => _repeatCount;
        set
        {
            var normalized = Math.Clamp(value, 1, 100000);
            if (SetProperty(ref _repeatCount, normalized))
            {
                RaisePropertyChanged(nameof(RepeatDisplay));
            }
        }
    }

    /// <summary>每次宏执行后的冷却时长。</summary>
    public TimeSpan CooldownAfter
    {
        get => _cooldownAfter;
        set
        {
            var normalized = value < TimeSpan.Zero ? TimeSpan.Zero : value;
            if (SetProperty(ref _cooldownAfter, normalized))
            {
                RaisePropertyChanged(nameof(CooldownDisplay));
                RaisePropertyChanged(nameof(CooldownText));
            }
        }
    }

    /// <summary>独立倍速覆盖；null 表示继承全局倍速。</summary>
    public double? SpeedOverride
    {
        get => _speedOverride;
        set
        {
            double? normalized = value is null ? null : Math.Clamp(value.Value, 0.1, 20.0);
            if (SetProperty(ref _speedOverride, normalized))
            {
                RaisePropertyChanged(nameof(SpeedDisplay));
                RaisePropertyChanged(nameof(SpeedText));
            }
        }
    }

    /// <summary>内存宏的内联快照，确保零磁盘依赖且宏库改动不会污染队列。</summary>
    public MacroRecording? InlineMacro
    {
        get => _inlineMacro;
        set
        {
            if (SetProperty(ref _inlineMacro, value))
            {
                RaisePropertyChanged(nameof(DurationDisplay));
                RaisePropertyChanged(nameof(EffectiveDurationMs));
            }
        }
    }

    /// <summary>运行时状态（不持久化）。</summary>
    [JsonIgnore]
    public string Status
    {
        get => !IsEnabled ? "已禁用" : _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                RaisePropertyChanged(nameof(Status));
            }
        }
    }

    [JsonIgnore]
    public double LastDurationMs
    {
        get => _lastDurationMs;
        set
        {
            if (SetProperty(ref _lastDurationMs, value))
            {
                RaisePropertyChanged(nameof(DurationDisplay));
            }
        }
    }

    [JsonIgnore]
    public string SourceDisplay => SourceKind == MacroSourceKind.Memory ? "内存宏" : "文件";

    /// <summary>当前批次内的显示序号（不持久化）。</summary>
    [JsonIgnore]
    public int Order
    {
        get => _order;
        set => SetProperty(ref _order, value);
    }

    [JsonIgnore]
    public string FilePathDisplay => SourceKind == MacroSourceKind.ExternalFile
        ? (string.IsNullOrWhiteSpace(FilePath) ? "（未选择文件）" : FilePath!)
        : "内存宏库";

    [JsonIgnore]
    public string RepeatDisplay => $"{RepeatCount} 次";

    [JsonIgnore]
    public string CooldownDisplay => CooldownAfter == TimeSpan.Zero
        ? "无"
        : $"{CooldownAfter.Minutes:00}:{CooldownAfter.Seconds:00}";

    [JsonIgnore]
    public string SpeedDisplay => SpeedOverride is null ? "继承" : $"{SpeedOverride.Value:0.##}x";

    [JsonIgnore]
    public string DurationDisplay
    {
        get
        {
            if (_lastDurationMs > 0)
            {
                return $"{_lastDurationMs / 1000.0:0.0}s";
            }

            if (InlineMacro is { IsEmpty: false } macro)
            {
                return macro.DurationText;
            }

            return "--";
        }
    }

    [JsonIgnore]
    public double EffectiveDurationMs => _lastDurationMs > 0
        ? _lastDurationMs
        : InlineMacro?.DurationMs ?? 0;

    /// <summary>可编辑的倍速文本，支持“继承”、内置倍速与自定义正数。</summary>
    [JsonIgnore]
    public string SpeedText
    {
        get => SpeedOverride is null ? "继承" : $"{SpeedOverride.Value:0.##}x";
        set
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length == 0 || text is "继承" or "默认" or "inherit")
            {
                SpeedOverride = null;
                return;
            }

            text = text.TrimEnd('x', 'X').Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) &&
                speed > 0)
            {
                SpeedOverride = speed;
            }
            else
            {
                RaisePropertyChanged(nameof(SpeedText));
            }
        }
    }

    /// <summary>可编辑的冷却文本（如 “0分30秒” 或 “30”）。</summary>
    [JsonIgnore]
    public string CooldownText
    {
        get => $"{CooldownAfter.Minutes}分{CooldownAfter.Seconds:00}秒";
        set
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length == 0 || text == "无")
            {
                CooldownAfter = TimeSpan.Zero;
                return;
            }

            var match = CooldownPattern.Match(text);
            if (match.Success && (match.Groups["m"].Success || match.Groups["s"].Success))
            {
                var minutes = match.Groups["m"].Success ? int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
                var seconds = match.Groups["s"].Success ? int.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture) : 0;
                CooldownAfter = TimeSpan.FromSeconds(minutes * 60 + seconds);
                return;
            }

            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var totalSeconds) &&
                totalSeconds >= 0)
            {
                CooldownAfter = TimeSpan.FromSeconds(totalSeconds);
            }
            else
            {
                RaisePropertyChanged(nameof(CooldownText));
            }
        }
    }

    public QueueItem Clone(bool newIdentity = true)
    {
        return new QueueItem
        {
            Id = newIdentity ? Guid.NewGuid() : Id,
            IsEnabled = IsEnabled,
            MacroName = MacroName,
            SourceKind = SourceKind,
            MacroId = MacroId,
            FilePath = FilePath,
            RepeatCount = RepeatCount,
            CooldownAfter = CooldownAfter,
            SpeedOverride = SpeedOverride,
            InlineMacro = InlineMacro,
            Status = "待执行"
        };
    }
}
