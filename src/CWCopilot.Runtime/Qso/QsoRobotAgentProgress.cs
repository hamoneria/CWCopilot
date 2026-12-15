using CWCopilot.Domain.Qso;

namespace CWCopilot.Runtime.Qso;

public sealed record QsoRobotAgentProgress(
    string Stage,
    int CqCallsSent,
    int MaximumCqCalls,
    DateTimeOffset? DeadlineUtc = null,
    QsoSuggestionKind? SuggestionKind = null,
    string? TransmitText = null,
    int CqCycleNumber = 1,
    int TotalTransmissions = 0,
    int TimingSeed = 0,
    string? RemoteCallsign = null,
    string? Detail = null);
