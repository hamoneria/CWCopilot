namespace CWCopilot.Runtime.Ai;

public sealed record AiRobotAgentRunResult(
    bool Completed,
    string Outcome,
    int MessagesSent,
    IReadOnlyList<AiRobotAgentAuditEvent> Audit);
