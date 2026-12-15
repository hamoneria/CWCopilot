using CWCopilot.Runtime.Qso;

namespace CWCopilot.Cli;

public static class QsoRobotAuditLogWriter
{
    public static async Task<string> WriteAsync(
        QsoRobotAgentRunResult result,
        string directory,
        DateTimeOffset timestampUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        await using QsoRobotAuditJournal journal = await QsoRobotAuditJournal.CreateAsync(
                directory,
                timestampUtc,
                cancellationToken)
            .ConfigureAwait(false);
        foreach (QsoRobotAgentAuditEvent auditEvent in result.Audit)
        {
            await journal.AppendEventAsync(auditEvent, cancellationToken)
                .ConfigureAwait(false);
        }

        await journal.AppendResultAsync(result, cancellationToken).ConfigureAwait(false);
        return journal.Path;
    }
}
