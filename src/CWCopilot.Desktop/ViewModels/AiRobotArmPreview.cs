namespace CWCopilot.Desktop.ViewModels;

public sealed record AiRobotArmPreview(
    long FrequencyHz,
    int WordsPerMinute,
    int RfPowerLevel,
    string? RemoteCallsign,
    int SessionDurationSeconds,
    int MaximumMessages,
    string ProviderDisplayName,
    bool HumanizedTiming = false,
    int TimingSeed = 0,
    bool InitiateCq = false,
    int MaximumCqCalls = 3,
    int ListenBeforeTransmitSeconds = 60,
    int ReplyWaitSeconds = 25,
    int ListenBetweenCqCyclesSeconds = 300);
