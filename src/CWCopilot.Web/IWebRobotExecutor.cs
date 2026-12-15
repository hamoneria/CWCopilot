using CWCopilot.Runtime.Qso;

namespace CWCopilot.Web;

public interface IWebRobotExecutor
{
    Task<QsoRobotAgentRunResult> RunAsync(
        QsoRobotAgentRunOptions options,
        IQsoRobotAgentAuditSink auditSink,
        IQsoRobotAgentProgressSink progressSink,
        CancellationToken cancellationToken);
}

public sealed class WebRobotExecutor(WebOperatorSession operatorSession) : IWebRobotExecutor
{
    public Task<QsoRobotAgentRunResult> RunAsync(
        QsoRobotAgentRunOptions options,
        IQsoRobotAgentAuditSink auditSink,
        IQsoRobotAgentProgressSink progressSink,
        CancellationToken cancellationToken) =>
        operatorSession.RunRobotAsync(options, auditSink, progressSink, cancellationToken);
}
