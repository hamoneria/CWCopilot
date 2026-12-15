namespace CWCopilot.Runtime.Ai;

public sealed record AiRobotAgentProgress(
    string Phase,
    string? RemoteCallsign,
    string? TransmitText,
    int MessagesSent,
    string Detail,
    int TimingSeed = 0,
    DateTimeOffset? DeadlineUtc = null,
    int CqCallsSent = 0,
    int MaximumCqCalls = 0,
    int CqCycleNumber = 1);

public interface IAiRobotAgentProgressSink
{
    ValueTask ReportAsync(
        AiRobotAgentProgress progress,
        CancellationToken cancellationToken = default);
}
