namespace CWCopilot.Web;

public sealed record WebRobotPreview(
    long FrequencyHz,
    int WordsPerMinute,
    int RfPowerLevel,
    int SessionDurationSeconds,
    bool InitiateCq,
    int MaximumCqCalls,
    string Strategy,
    string Plan);
