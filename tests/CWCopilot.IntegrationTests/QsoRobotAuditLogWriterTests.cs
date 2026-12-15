using CWCopilot.Cli;
using CWCopilot.Domain.Qso;
using CWCopilot.Runtime.Ai;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.IntegrationTests;

public sealed class QsoRobotAuditLogWriterTests
{
    [Fact]
    public async Task WritesMetadataOnlyPrivateAudit()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-audit-{Guid.NewGuid():N}");
        try
        {
            QsoRobotAgentRunResult result = new(
                true,
                "completed",
                QsoPhase.Completed,
                [
                    new QsoRobotAgentAuditEvent(
                        1,
                        QsoSuggestionKind.AnswerCq,
                        24,
                        8.5,
                        "allowed",
                        AgentAccepted: true,
                        RadioStateRestored: true)
                ]);

            string path = await QsoRobotAuditLogWriter.WriteAsync(
                result,
                directory,
                DateTimeOffset.UnixEpoch);
            string text = await File.ReadAllTextAsync(path);

            Assert.Contains("completed", text, StringComparison.Ordinal);
            Assert.Contains("characterCount", text, StringComparison.Ordinal);
            Assert.DoesNotContain("XX0TEST", text, StringComparison.Ordinal);
            Assert.DoesNotContain("receivedText", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("transmitText", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task FlushesEveryEventAndMarksInterruptedSessionOnDispose()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-audit-{Guid.NewGuid():N}");
        try
        {
            string path;
            await using (QsoRobotAuditJournal journal = await QsoRobotAuditJournal.CreateAsync(
                directory,
                DateTimeOffset.UnixEpoch))
            {
                path = journal.Path;
                await journal.AppendEventAsync(
                    new QsoRobotAgentAuditEvent(
                        1,
                        QsoSuggestionKind.AnswerCq,
                        24,
                        8.5,
                        "allowed",
                        AgentAccepted: true,
                        RadioStateRestored: true));

                string beforeDispose = await ReadWhileOpenAsync(path);
                Assert.Contains("session_started", beforeDispose, StringComparison.Ordinal);
                Assert.Contains("characterCount", beforeDispose, StringComparison.Ordinal);
            }

            string afterDispose = await File.ReadAllTextAsync(path);
            Assert.Contains("interrupted", afterDispose, StringComparison.Ordinal);
            Assert.DoesNotContain("XX0TEST", afterDispose, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AiRobotAuditContainsOnlyMetadataAndFlushesTerminalResult()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-ai-audit-{Guid.NewGuid():N}");
        try
        {
            string path;
            AiRobotAgentAuditEvent auditEvent = new(
                1,
                "synthetic-ai",
                ProviderUsesNetwork: false,
                ProviderCalled: true,
                ReceivedCharacters: 28,
                ReplyCharacters: 12,
                HistoryTurns: 0,
                SharedFacts: 0,
                AiDecision: "allowed",
                MessageCharacters: 35,
                EstimatedDurationSeconds: 8.5,
                AgentPolicyDecision: "allowed",
                AgentAccepted: true,
                RadioStateRestored: true);
            await using (AiRobotAuditJournal journal = await AiRobotAuditJournal.CreateAsync(
                directory,
                DateTimeOffset.UnixEpoch))
            {
                path = journal.Path;
                await journal.AppendEventAsync(auditEvent);
                await journal.AppendResultAsync(
                    new AiRobotAgentRunResult(
                        true,
                        "message_limit_reached",
                        1,
                        [auditEvent]));
            }

            string text = await File.ReadAllTextAsync(path);
            Assert.Contains("message_limit_reached", text, StringComparison.Ordinal);
            Assert.Contains("messageCharacters", text, StringComparison.Ordinal);
            Assert.DoesNotContain("XX0TEST", text, StringComparison.Ordinal);
            Assert.DoesNotContain("receivedText", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("transmitText", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("replyBody", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<string> ReadWhileOpenAsync(string path)
    {
        await using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 4096,
            useAsync: true);
        using StreamReader reader = new(stream);
        return await reader.ReadToEndAsync();
    }
}
