using CWCopilot.Application.Qso;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;

namespace CWCopilot.UnitTests;

public sealed class QsoRobotDryRunSessionTests
{
    private static readonly DateTimeOffset StartedAtUtc =
        new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PlaysCompleteQsoWithoutAgentOrMessageTextInAudit()
    {
        QsoRobotDryRunSession session = CreateSession(CreateEnabledPolicy());

        QsoRobotDryRunEvent answer = session.ProcessReceived(
            "CQ CQ DE XX1TEST K",
            StartedAtUtc.AddSeconds(1));
        QsoRobotDryRunEvent exchange = session.ProcessReceived(
            "XX0TEST DE XX1TEST UR RST 579 579 BK",
            StartedAtUtc.AddSeconds(20));
        QsoRobotDryRunEvent closing = session.ProcessReceived(
            "XX0TEST DE XX1TEST TU 73 SK",
            StartedAtUtc.AddSeconds(40));

        Assert.True(answer.Decision.Allowed);
        Assert.True(exchange.Decision.Allowed);
        Assert.True(closing.Decision.Allowed);
        Assert.Equal(QsoSuggestionKind.AnswerCq, answer.SuggestionKind);
        Assert.Equal(QsoSuggestionKind.SendExchange, exchange.SuggestionKind);
        Assert.Equal(QsoSuggestionKind.CloseQso, closing.SuggestionKind);
        Assert.Equal(QsoPhase.Completed, session.Phase);
        Assert.Equal(3, session.Audit.Count);
        Assert.All(session.Audit, item => Assert.True(item.MessageCharacters > 0));
        Assert.DoesNotContain(
            "XX1TEST",
            string.Join(' ', session.Audit.Select(static item => item.ToString())),
            StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultPolicyDoesNotAdvancePastPreparedReply()
    {
        QsoRobotDryRunSession session = CreateSession(new QsoRobotSafetyPolicy());

        QsoRobotDryRunEvent auditEvent = session.ProcessReceived(
            "CQ DE XX1TEST K",
            StartedAtUtc.AddSeconds(1));

        Assert.False(auditEvent.Decision.Allowed);
        Assert.Equal("operator_lock", auditEvent.Decision.Code);
        Assert.Equal(QsoPhase.AwaitingCallReplyConfirmation, session.Phase);
    }

    [Fact]
    public void StopPreventsPreparedReplyAndIsAudited()
    {
        QsoRobotDryRunSession session = CreateSession(CreateEnabledPolicy());
        session.RequestStop();

        QsoRobotDryRunEvent auditEvent = session.ProcessReceived(
            "CQ DE XX1TEST K",
            StartedAtUtc.AddSeconds(1));

        Assert.False(auditEvent.Decision.Allowed);
        Assert.Equal("stop_requested", auditEvent.Decision.Code);
        Assert.Equal(QsoPhase.AwaitingCallReplyConfirmation, session.Phase);
    }

    [Fact]
    public void NoiseCreatesMetadataOnlyNoActionAuditEvent()
    {
        QsoRobotDryRunSession session = CreateSession(CreateEnabledPolicy());

        QsoRobotDryRunEvent auditEvent = session.ProcessReceived(
            "QRN TEST",
            StartedAtUtc.AddSeconds(1));

        Assert.Equal("no_action", auditEvent.Decision.Code);
        Assert.Null(auditEvent.SuggestionKind);
        Assert.Equal(0, auditEvent.MessageCharacters);
        Assert.Equal(QsoPhase.Listening, session.Phase);
    }

    private static QsoRobotDryRunSession CreateSession(QsoRobotSafetyPolicy policy) =>
        new(
            new OperatorProfile("XX0TEST", "TESTOP", "TESTVILLE"),
            policy,
            frequencyHz: 14_060_000,
            rfPowerLevel: 13,
            wordsPerMinute: 20,
            StartedAtUtc);

    private static QsoRobotSafetyPolicy CreateEnabledPolicy() =>
        new(
            new QsoRobotSafetyOptions
            {
                OperatorEnabled = true,
                AgentAutomaticTransmitCapabilityEnabled = true
            });
}
