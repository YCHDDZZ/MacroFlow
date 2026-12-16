using CommunityToolkit.Mvvm.ComponentModel;

namespace MacroFlow.App.ViewModels;

/// <summary>录制工具条的展示状态（实际录制由 MainViewModel 协调）。</summary>
public partial class RecorderViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isRecording;

    [ObservableProperty]
    private string _macroName = "宏_01";

    [ObservableProperty]
    private int _eventCount;

    [ObservableProperty]
    private string _statusText = "就绪";

    [ObservableProperty]
    private bool _addToBatchNext;

    public void MarkStarted(string macroName, bool addToBatch)
    {
        MacroName = macroName;
        AddToBatchNext = addToBatch;
        EventCount = 0;
        IsRecording = true;
        StatusText = addToBatch ? "录制中 · 完成后加入当前批次" : "录制中 · 完成后进入宏库";
    }

    public void UpdateCount(int count)
    {
        EventCount = count;
    }

    public void MarkStopped(string? savedName, int eventCount, bool addedToBatch)
    {
        IsRecording = false;
        EventCount = eventCount;
        StatusText = savedName is null
            ? "就绪"
            : addedToBatch
                ? $"已加入批次：{savedName}"
                : $"已存入宏库：{savedName}";
    }
}
