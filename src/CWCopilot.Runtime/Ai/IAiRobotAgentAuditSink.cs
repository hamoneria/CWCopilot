namespace CWCopilot.Runtime.Ai;

public interface IAiRobotAgentAuditSink
{
    ValueTask AppendEventAsync(
        AiRobotAgentAuditEvent auditEvent,
        CancellationToken cancellationToken = default);
}
