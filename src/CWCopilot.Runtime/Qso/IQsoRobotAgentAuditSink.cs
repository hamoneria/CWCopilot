namespace CWCopilot.Runtime.Qso;

public interface IQsoRobotAgentAuditSink
{
    ValueTask AppendEventAsync(
        QsoRobotAgentAuditEvent auditEvent,
        CancellationToken cancellationToken = default);
}
