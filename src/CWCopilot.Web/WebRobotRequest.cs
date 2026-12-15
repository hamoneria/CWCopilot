using CWCopilot.Contracts;

namespace CWCopilot.Web;

public sealed record WebRobotRequest(
    long FrequencyHz,
    int WordsPerMinute = 20,
    int RfPowerLevel = AgentProtocol.DefaultRfPowerLevel,
    int SessionDurationSeconds = 3_600,
    bool InitiateCq = false,
    int MaximumCqCalls = 3,
    int QuietSeconds = 60,
    int ReplyWaitSeconds = 25,
    int CycleListenSeconds = 300,
    string? Confirmation = null);
