using CWCopilot.Runtime.Qso;

namespace CWCopilot.Cli;

internal sealed class QsoRobotProgressAuditSink(
    TextWriter output,
    IQsoRobotAgentAuditSink? inner = null) :
    IQsoRobotAgentAuditSink,
    IQsoRobotAgentProgressSink
{
    public async ValueTask AppendEventAsync(
        QsoRobotAgentAuditEvent auditEvent,
        CancellationToken cancellationToken = default)
    {
        if (inner is not null)
        {
            await inner.AppendEventAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }

        await output.WriteLineAsync(
                $"Robot step {auditEvent.Sequence}: {auditEvent.SuggestionKind}; " +
                $"{auditEvent.CharacterCount} chars; " +
                $"{auditEvent.EstimatedDurationSeconds:0.0} s; " +
                $"policy {auditEvent.PolicyDecision}; accepted {auditEvent.AgentAccepted}; " +
                $"restore {auditEvent.RadioStateRestored}.")
            .ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ReportAsync(
        QsoRobotAgentProgress progress,
        CancellationToken cancellationToken = default)
    {
        string deadline = progress.DeadlineUtc is null
            ? "-"
            : progress.DeadlineUtc.Value.ToString("HH:mm:ss 'UTC'", System.Globalization.CultureInfo.InvariantCulture);
        await output.WriteLineAsync(
                $"Robot state: {progress.Stage}; cycle {progress.CqCycleNumber}; " +
                $"CQ {progress.CqCallsSent}/{progress.MaximumCqCalls}; " +
                $"TX total {progress.TotalTransmissions}; deadline {deadline}.")
            .ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
