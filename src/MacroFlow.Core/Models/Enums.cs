namespace MacroFlow.Core.Models;

/// <summary>宏事件类型。</summary>
public enum MacroEventType
{
    MouseMove = 0,
    MouseDown = 1,
    MouseUp = 2,
    MouseWheel = 3,
    KeyDown = 4,
    KeyUp = 5
}

/// <summary>鼠标按键。</summary>
public enum MouseButton
{
    None = 0,
    Left = 1,
    Right = 2,
    Middle = 3,
    X1 = 4,
    X2 = 5
}

/// <summary>宏任务项来源。</summary>
public enum MacroSourceKind
{
    Memory = 0,
    ExternalFile = 1
}

/// <summary>批次触发方式。</summary>
public enum BatchTriggerMode
{
    OneTime = 0,
    DailyTime = 1,
    DelayAfterPrevious = 2
}

/// <summary>批次轮次策略。</summary>
public enum BatchRepeatPolicy
{
    Once = 0,
    RepeatN = 1,
    Loop = 2
}

/// <summary>批次超时冲突策略。</summary>
public enum CatchUpPolicy
{
    CatchUpImmediately = 0,
    SkipExpired = 1
}

/// <summary>调度器状态。</summary>
public enum SchedulerState
{
    Idle = 0,
    Standby = 1,
    RunningMacro = 2,
    Cooldown = 3,
    Paused = 4,
    Stopping = 5,
    Completed = 6,
    Aborted = 7
}

/// <summary>暂停发生时所处的状态。</summary>
public enum SchedulerPauseOrigin
{
    None = 0,
    Standby = 1,
    RunningMacro = 2,
    Cooldown = 3
}

/// <summary>日志级别。</summary>
public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3
}
