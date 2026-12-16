using MacroFlow.Core.Models;

namespace MacroFlow.Core.Abstractions;

/// <summary>键鼠录制器。</summary>
public interface IInputRecorder
{
    bool IsRecording { get; }

    int EventCount { get; }

    void Start(RecordingOptions options);

    /// <summary>停止录制并返回全新不可变录像（不写任何文件）。</summary>
    /// <summary>停止录制并生成宏；trimTailMs 用于丢弃结尾「停止录制」那一下点击。</summary>
    MacroRecording Stop(string name, double trimTailMs = 0);

    /// <summary>放弃当前录制。</summary>
    void Abort();
}

/// <summary>回放参数。</summary>
public sealed record PlaybackOptions
{
    public double Speed { get; init; } = 1.0;

    public static PlaybackOptions Default { get; } = new();
}

/// <summary>高精度回放器。</summary>
public interface IInputPlayer
{
    bool IsPlaying { get; }

    Task PlayAsync(MacroRecording macro, PlaybackOptions options, CancellationToken cancellationToken);

    /// <summary>暂停回放并立即释放所有按下的键。</summary>
    void Pause();

    /// <summary>恢复回放并重新校准计时基准。</summary>
    void Resume();

    /// <summary>释放回放期间按下但未抬起的全部按键与鼠标键。</summary>
    void ResetInputState();
}
