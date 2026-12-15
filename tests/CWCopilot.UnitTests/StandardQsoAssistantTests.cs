using CWCopilot.Application.Qso;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;

namespace CWCopilot.UnitTests;

public sealed class StandardQsoAssistantTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForeignAddressIsIgnoredAndCorrectRepeatSelectsActualSender(bool afterOwnCq)
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"), allowDirectedStart: true, requireTurnEnd: true);
        if (afterOwnCq) assistant.ConfirmSent(assistant.PrepareOutgoingCq());
        Assert.Null(assistant.ProcessReceived("XX2TEST DE XX1TEST XX1TEST K"));
        Assert.Null(assistant.ProcessReceived("XX2TEST DE XX1TEST QSO XX0TEST BK"));
        Assert.Null(assistant.RemoteCallsign);
        Assert.Null(assistant.PendingSuggestion);
        QsoSuggestion reply = Assert.IsType<QsoSuggestion>(assistant.ProcessReceived("XX0TEST DE XX1TEST XX1TEST K"));
        Assert.Equal("XX1TEST", reply.RemoteCallsign);
        Assert.StartsWith("XX1TEST DE XX0TEST R UR RST 599", reply.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("XX2TEST", reply.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ForeignExchangeMentioningOurCallDoesNotAdvanceActiveQso()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        assistant.ConfirmSent(assistant.ProcessReceived("CQ DE XX1TEST K")!);
        Assert.Null(assistant.ProcessReceived("XX2TEST DE XX1TEST RST 579 QSO XX0TEST BK"));
        Assert.Equal(QsoPhase.AwaitingExchange, assistant.Phase);
        Assert.Null(assistant.ReceivedRst);
        Assert.NotNull(assistant.ProcessReceived("XX0TEST DE XX1TEST RST 579 BK"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyEditedDraftCannotConfirmPendingTransmission(string text)
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        QsoSuggestion pending = assistant.ProcessReceived("CQ DE XX1TEST K")!;
        Assert.False(assistant.MatchesPendingPurpose(text));
        assistant.UpdatePendingText(text);
        Assert.Equal(pending, assistant.PendingSuggestion);
        Assert.Equal(QsoPhase.AwaitingCallReplyConfirmation, assistant.Phase);
    }

    [Theory]
    [InlineData("??? NAME TEST 599")]
    [InlineData("999")]
    [InlineData("500")]
    [InlineData("2026")]
    public void DamagedReportDoesNotAdvanceExchangeOrBorrowLaterNumbers(string report)
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        assistant.ConfirmSent(assistant.ProcessReceived("CQ DE XX1TEST K")!);
        Assert.Null(assistant.ProcessReceived($"XX0TEST DE XX1TEST RST {report} BK"));
        Assert.Null(assistant.ReceivedRst);
        Assert.Equal(QsoPhase.AwaitingExchange, assistant.Phase);
    }

    [Fact]
    public void CutNumberReportIsNormalizedForLogbook()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        assistant.ConfirmSent(assistant.ProcessReceived("CQ DE XX1TEST K")!);
        Assert.NotNull(assistant.ProcessReceived("XX0TEST DE XX1TEST RST 5NN BK"));
        Assert.Equal("599", assistant.ReceivedRst);
    }

    [Fact]
    public void ForecastFollowsBothSidesWithoutAdvancingOrInventingReceivedReport()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST", "TEST", "TESTVILLE"));
        Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", assistant.PreviewRemainingTransmissions(planOutgoingCq: true)[0].Text);
        Assert.Equal(QsoPhase.Listening, assistant.Phase);
        QsoSuggestion answer = assistant.ProcessReceived("CQ DE XX1TEST K")!;
        var forecast = assistant.PreviewRemainingTransmissions();
        Assert.Equal(4, forecast.Count);
        Assert.True(forecast[0].IsReceived);
        Assert.Contains("XX0TEST DE XX1TEST", forecast[0].Text);
        Assert.Contains("[RST]", forecast[0].Text);
        Assert.False(forecast[1].IsReceived);
        Assert.Contains("NAME TEST QTH TESTVILLE", forecast[1].Text);
        Assert.Equal(QsoPhase.AwaitingCallReplyConfirmation, assistant.Phase);
        Assert.Null(assistant.ReceivedRst);
        Assert.Same(answer, assistant.PendingSuggestion);
        assistant.ConfirmSent(answer);
        QsoSuggestion exchange = assistant.ProcessReceived("XX0TEST DE XX1TEST R UR RST 579 BK")!;
        Assert.Equal(2, assistant.PreviewRemainingTransmissions().Count);
        assistant.ConfirmSent(exchange);
        QsoSuggestion closing = assistant.ProcessReceived("XX0TEST DE XX1TEST TU 73 SK")!;
        Assert.Empty(assistant.PreviewRemainingTransmissions());
        assistant.ConfirmSent(closing);
        Assert.Empty(assistant.PreviewRemainingTransmissions());
    }

    [Fact]
    public void CallingStationForecastWaitsForReplyBeforePlanningExchange()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        assistant.ConfirmSent(assistant.PrepareOutgoingCq());
        var forecast = assistant.PreviewRemainingTransmissions();
        Assert.Equal(5, forecast.Count);
        Assert.Equal("XX0TEST DE [CALL] [CALL] K", forecast[0].Text);
        assistant.ProcessReceived("XX0TEST DE XX1TEST K");
        Assert.Equal(3, assistant.PreviewRemainingTransmissions().Count);
        Assert.Contains("[RST]", assistant.PreviewRemainingTransmissions()[0].Text);
    }

    [Fact]
    public void LiveSessionWaitsForTurnEndAndKeepsCustomTextOutOfPhaseProgress()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"), requireTurnEnd: true);
        Assert.Null(assistant.ProcessReceived("CQ DE XX1TEST"));
        QsoSuggestion reply = Assert.IsType<QsoSuggestion>(assistant.ProcessReceived("CQ DE XX1TEST K"));
        assistant.ConfirmSent(reply);
        Assert.Null(assistant.ProcessReceived("XX0TEST DE XX1TEST R UR RST 599"));
        QsoSuggestion exchange = Assert.IsType<QsoSuggestion>(assistant.ProcessReceived("XX0TEST DE XX1TEST R UR RST 599 599 BK"));
        Assert.False(assistant.MatchesPendingPurpose("XX1TEST DE XX0TEST PSE QRS K"));
        Assert.True(assistant.MatchesPendingPurpose(exchange.Text.Replace("599", "579")));
        Assert.Equal(QsoPhase.AwaitingExchangeConfirmation, assistant.Phase);
    }
    [Fact]
    public void DirectedCallCanStartQsoAfterSwitchingFromManualMode()
    {
        StandardQsoAssistant caller = new(new OperatorProfile("XX1TEST"), allowDirectedStart: true);
        StandardQsoAssistant peer = new(new OperatorProfile("XX0TEST"));
        QsoSuggestion answer = Assert.IsType<QsoSuggestion>(peer.ProcessReceived("CQ CQ DE XX1TEST K"));
        peer.ConfirmSent(answer);
        QsoSuggestion exchange = Assert.IsType<QsoSuggestion>(caller.ProcessReceived(answer.Text));
        Assert.Equal(QsoSuggestionKind.SendExchange, exchange.Kind);
        caller.ConfirmSent(exchange);
        QsoSuggestion reply = Assert.IsType<QsoSuggestion>(peer.ProcessReceived(exchange.Text));
        peer.ConfirmSent(reply);
        QsoSuggestion closing = Assert.IsType<QsoSuggestion>(caller.ProcessReceived(reply.Text));
        caller.ConfirmSent(closing);
        QsoSuggestion final = Assert.IsType<QsoSuggestion>(peer.ProcessReceived(closing.Text));
        peer.ConfirmSent(final);
        Assert.Equal(QsoPhase.Completed, caller.Phase);
        Assert.Equal(QsoPhase.Completed, peer.Phase);
        Assert.Equal("599", caller.ReceivedRst);
        Assert.Equal("599", peer.ReceivedRst);
    }

    [Fact]
    public void IdleAssistantIgnoresOwnCqAndCallsToOtherOperators()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        Assert.Null(assistant.ProcessReceived("CQ DE XX0TEST K"));
        Assert.Null(assistant.ProcessReceived("XX2TEST DE XX1TEST K"));
    }

    [Fact]
    public void BuildsStandardQsoAfterOwnOutgoingCq()
    {
        StandardQsoAssistant assistant = new(
            new OperatorProfile("XX0TEST", "TESTOP", "TESTVILLE"));

        QsoSuggestion cq = assistant.PrepareOutgoingCq();

        Assert.Equal(QsoSuggestionKind.CallCq, cq.Kind);
        Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", cq.Text);
        Assert.Equal(QsoPhase.AwaitingCqTransmissionConfirmation, assistant.Phase);
        assistant.ConfirmSent(cq);
        Assert.Equal(QsoPhase.AwaitingCallAnswer, assistant.Phase);

        QsoSuggestion exchange = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("XX0TEST DE XX1TEST K"));

        Assert.Equal("XX1TEST", assistant.RemoteCallsign);
        Assert.Equal(QsoSuggestionKind.SendExchange, exchange.Kind);
        Assert.Contains("RST 599", exchange.Text, StringComparison.Ordinal);
        Assert.Equal(QsoPhase.AwaitingExchangeConfirmation, assistant.Phase);
        assistant.ConfirmSent(exchange);

        QsoSuggestion closing = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("XX0TEST DE XX1TEST UR RST 579 579 BK"));

        Assert.Equal("579", assistant.ReceivedRst);
        Assert.Equal(QsoSuggestionKind.CloseQso, closing.Kind);
    }

    [Fact]
    public void OutgoingCqDoesNotAcceptUndirectedOrDamagedAnswer()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        assistant.ConfirmSent(assistant.PrepareOutgoingCq());

        Assert.Null(assistant.ProcessReceived("XX2TEST DE XX1TEST K"));
        Assert.Null(assistant.ProcessReceived("XX0?TEST DE XX1TEST K"));
        Assert.Equal(QsoPhase.AwaitingCallAnswer, assistant.Phase);
    }

    [Fact]
    public void CanPrepareBoundedRepeatWhileWaitingForCqAnswer()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        assistant.ConfirmSent(assistant.PrepareOutgoingCq());

        QsoSuggestion repeat = assistant.PrepareOutgoingCq();

        Assert.Equal(QsoSuggestionKind.CallCq, repeat.Kind);
        assistant.ConfirmSent(repeat);
        Assert.Equal(QsoPhase.AwaitingCallAnswer, assistant.Phase);
    }

    [Fact]
    public void BuildsConfirmedStandardQsoSequence()
    {
        OperatorProfile profile = new("xx0test", "Testop", "Testville");
        StandardQsoAssistant assistant = new(profile);

        QsoSuggestion callReply = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("CQ CQ DE XX1TEST XX1TEST K"));

        Assert.Equal(QsoSuggestionKind.AnswerCq, callReply.Kind);
        Assert.Equal("XX1TEST DE XX0TEST XX0TEST K", callReply.Text);
        Assert.True(callReply.RequiresConfirmation);
        assistant.ConfirmSent(callReply);
        Assert.Equal(QsoPhase.AwaitingExchange, assistant.Phase);

        QsoSuggestion exchange = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("XX0TEST DE XX1TEST UR RST 579 579 BK"));

        Assert.Equal("579", assistant.ReceivedRst);
        Assert.Contains("RST", exchange.Explanation, StringComparison.Ordinal);
        Assert.Equal(
            "XX1TEST DE XX0TEST R UR RST 599 599 NAME TESTOP QTH TESTVILLE BK",
            exchange.Text);
        assistant.ConfirmSent(exchange);

        QsoSuggestion closing = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("XX0TEST DE XX1TEST TU 73"));

        Assert.Equal("XX1TEST DE XX0TEST TU 73 SK", closing.Text);
        assistant.ConfirmSent(closing);
        Assert.Equal(QsoPhase.Completed, assistant.Phase);
    }

    [Fact]
    public void PreparesOneConfirmedClosingRepeatWhenThePeerRepeats73()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        QsoSuggestion reply = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("CQ DE XX1TEST K"));
        assistant.ConfirmSent(reply);
        QsoSuggestion exchange = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("XX0TEST DE XX1TEST UR RST 579 BK"));
        assistant.ConfirmSent(exchange);
        QsoSuggestion closing = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("XX0TEST DE XX1TEST TU 73 SK"));
        assistant.ConfirmSent(closing);

        QsoSuggestion repeatedClosing = Assert.IsType<QsoSuggestion>(
            assistant.PrepareClosingRepeat("XX0TEST DE XX1TEST 73 SK"));

        Assert.Equal(QsoSuggestionKind.CloseQso, repeatedClosing.Kind);
        Assert.Equal("XX1TEST DE XX0TEST TU 73 SK", repeatedClosing.Text);
        Assert.Equal(QsoPhase.AwaitingClosingConfirmation, assistant.Phase);
        assistant.ConfirmSent(repeatedClosing);
        Assert.Equal(QsoPhase.Completed, assistant.Phase);
    }

    [Fact]
    public void IgnoresNoiseAndRejectsUnconfirmedSubstitution()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));

        Assert.Null(assistant.ProcessReceived("QRN QRN TEST"));
        QsoSuggestion pending = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("CQ DE XX1TEST K"));
        QsoSuggestion replacement = pending with { Text = "ALTERED" };

        Assert.Throws<InvalidOperationException>(() => assistant.ConfirmSent(replacement));
        Assert.Equal(pending, assistant.ProcessReceived("CQ DE XX2TEST K"));
    }

    [Fact]
    public void AcceptsOperatorEditedTextForTheOriginalPendingSuggestion()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        QsoSuggestion pending = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("CQ DE XX1TEST K"));

        assistant.ConfirmSent(pending, "XX1TEST DE XX0TEST K");

        Assert.Equal(QsoPhase.AwaitingExchange, assistant.Phase);
    }

    [Theory]
    [InlineData("CQ DE XX1?EST K")]
    [InlineData("CQ CQ DE ?X1TEST K")]
    [InlineData("CQ DE XX1TEST? K")]
    public void DoesNotGuessCallsignWhenDecoderReportedUnknownCharacter(string decodedText)
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));

        Assert.Null(assistant.ProcessReceived(decodedText));
        Assert.Equal(QsoPhase.Listening, assistant.Phase);
        Assert.Null(assistant.RemoteCallsign);
    }

    [Fact]
    public void DoesNotTreatDamagedOwnCallsignAsAnAddressedExchange()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        QsoSuggestion reply = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("CQ DE XX1TEST K"));
        assistant.ConfirmSent(reply);

        Assert.Null(assistant.ProcessReceived("XX0?TEST DE XX1TEST UR RST 579 BK"));
        Assert.Equal(QsoPhase.AwaitingExchange, assistant.Phase);
    }

    [Fact]
    public void DoesNotAdvanceQsoFromAnotherStation()
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"));
        QsoSuggestion reply = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("CQ DE XX1TEST K"));
        assistant.ConfirmSent(reply);

        Assert.Null(assistant.ProcessReceived("XX0TEST DE XX2TEST UR RST 579 BK"));
        Assert.Equal(QsoPhase.AwaitingExchange, assistant.Phase);
        Assert.Null(assistant.ReceivedRst);

        QsoSuggestion exchange = Assert.IsType<QsoSuggestion>(
            assistant.ProcessReceived("XX0TEST DE XX1TEST UR RST 579 BK"));
        assistant.ConfirmSent(exchange);

        Assert.Null(assistant.ProcessReceived("XX0TEST DE XX2TEST TU 73 SK"));
        Assert.Equal(QsoPhase.AwaitingClosing, assistant.Phase);
    }
}
