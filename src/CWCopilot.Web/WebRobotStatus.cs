namespace CWCopilot.Web;

public sealed record WebRobotStatus(
    bool Active,
    string Stage,
    string Activity,
    string NextAction,
    int CqCallsSent,
    int MaximumCqCalls,
    int CqCycleNumber,
    int TotalTransmissions,
    DateTimeOffset? DeadlineUtc,
    string? Outcome,
    string? Error,
    WebTransmitPreview? CurrentTransmission);
