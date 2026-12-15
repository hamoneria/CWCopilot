namespace CWCopilot.Desktop.ViewModels;

public sealed record CqRobotArmPreview(
    long FrequencyHz,
    int WordsPerMinute,
    int RfPowerLevel,
    bool InitiateCq,
    int MaximumCqCalls,
    int QuietSeconds,
    int ReplyWaitSeconds,
    int CycleListenSeconds,
    int SessionDurationSeconds,
    bool HumanizedTiming = false,
    int TimingSeed = 0);
