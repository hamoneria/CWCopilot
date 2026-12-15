using CWCopilot.Runtime.Ai;

namespace CWCopilot.Cli;

public sealed class AiRobotProgressAuditSink(
    TextWriter output,
    IAiRobotAgentAuditSink? inner = null) : IAiRobotAgentAuditSink
{
    public async ValueTask AppendEventAsync(
        AiRobotAgentAuditEvent auditEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        await output.WriteLineAsync(
                $"AI step {auditEvent.Sequence}: provider={auditEvent.ProviderId}; " +
                $"network={auditEvent.ProviderUsesNetwork}; ai={auditEvent.AiDecision}; " +
                $"agent={auditEvent.AgentPolicyDecision}; chars={auditEvent.MessageCharacters}; " +
                $"tx={auditEvent.AgentAccepted}; restore={auditEvent.RadioStateRestored}.")
            .ConfigureAwait(false);
        if (inner is not null)
        {
            await inner.AppendEventAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }
    }
}
