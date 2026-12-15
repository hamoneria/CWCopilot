using CWCopilot.Domain.Qso;
using CWCopilot.Web;

namespace CWCopilot.UnitTests;

public sealed class WebQsoSessionTests
{
    [Fact]
    public async Task OutgoingCqRemainsPendingUntilConfirmedTransmission()
    {
        WebOperatorSessionTests.FakeAgentClient agent = new();
        WebEventBuffer eventBuffer = new(agent);
        using WebQsoSession session = new(agent, eventBuffer);

        WebQsoStatus enabled = await session.SetEnabledAsync(true, CancellationToken.None);
        WebQsoStatus prepared = session.PrepareCq();

        Assert.True(enabled.Enabled);
        Assert.Equal(QsoPhase.AwaitingCqTransmissionConfirmation, prepared.Phase);
        Assert.Contains("XX0TEST", prepared.Suggestion?.Text, StringComparison.Ordinal);

        session.ConfirmTransmitted(prepared.Suggestion?.Revision, prepared.Suggestion!.Text);

        Assert.Equal(QsoPhase.AwaitingCallAnswer, session.GetStatus().Phase);
        Assert.Null(session.GetStatus().Suggestion);
    }

    [Fact]
    public async Task IncomingCqPreparesEditableReplyWithoutTransmitting()
    {
        WebOperatorSessionTests.FakeAgentClient agent = new();
        WebEventBuffer eventBuffer = new(agent);
        using WebQsoSession session = new(agent, eventBuffer);
        await session.SetEnabledAsync(true, CancellationToken.None);

        session.ProcessDecoded("CQ CQ DE XX1TEST XX1TEST K");

        WebQsoStatus status = session.GetStatus();
        Assert.Equal(QsoPhase.AwaitingCallReplyConfirmation, status.Phase);
        Assert.Equal(QsoSuggestionKind.AnswerCq, status.Suggestion?.Kind);
        Assert.Equal("XX1TEST DE XX0TEST XX0TEST K", status.Suggestion?.Text);
        Assert.Equal(0, agent.SendCalls);
    }

    [Fact]
    public async Task UncertainCallsignIsNotGuessed()
    {
        WebOperatorSessionTests.FakeAgentClient agent = new();
        WebEventBuffer eventBuffer = new(agent);
        using WebQsoSession session = new(agent, eventBuffer);
        await session.SetEnabledAsync(true, CancellationToken.None);

        session.ProcessDecoded("CQ CQ DE XX?TEST K");

        WebQsoStatus status = session.GetStatus();
        Assert.Equal(QsoPhase.Listening, status.Phase);
        Assert.Null(status.Suggestion);
        Assert.Equal(0, agent.SendCalls);
    }

    [Fact]
    public async Task CompletedQsoProducesPrivateLogRecordForCurrentLease()
    {
        DateTimeOffset startedAtUtc = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        WebOperatorSessionTests.FakeAgentClient agent = new();
        WebEventBuffer eventBuffer = new(agent);
        using WebQsoSession qso = new(agent, eventBuffer);
        using WebOperatorSession web = new(
            agent,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WebOperatorSession>.Instance);
        await qso.SetEnabledAsync(true, CancellationToken.None);
        await web.AcquireAsync(CancellationToken.None);

        qso.ProcessDecoded("CQ DE XX1TEST K", startedAtUtc);
        WebQsoStatus reply = qso.GetStatus();
        qso.ConfirmTransmitted(reply.Suggestion?.Revision, reply.Suggestion!.Text);
        qso.ProcessDecoded("XX0TEST DE XX1TEST UR RST 579 BK");
        WebQsoStatus exchange = qso.GetStatus();
        qso.ConfirmTransmitted(exchange.Suggestion?.Revision, exchange.Suggestion!.Text);
        qso.ProcessDecoded("XX0TEST DE XX1TEST TU 73 SK");
        WebQsoStatus closing = qso.GetStatus();

        WebCompletedQso? completed = qso.ConfirmTransmitted(
            closing.Suggestion?.Revision,
            closing.Suggestion!.Text);
        await web.AppendCompletedQsoAsync(completed!, 144_050_000, CancellationToken.None);

        Assert.Equal(QsoPhase.Completed, qso.GetStatus().Phase);
        Assert.Equal(1, agent.AppendQsoCalls);
        Assert.Equal("XX1TEST", agent.LastQso?.Callsign);
        Assert.Equal("599", agent.LastQso?.RstSent);
        Assert.Equal("579", agent.LastQso?.RstReceived);
        Assert.Equal(startedAtUtc, agent.LastQso?.StartedAtUtc);
    }
}
