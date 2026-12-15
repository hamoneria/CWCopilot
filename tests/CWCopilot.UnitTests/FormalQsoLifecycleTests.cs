using CWCopilot.Runtime.Ai;

namespace CWCopilot.UnitTests;

public sealed class FormalQsoLifecycleTests
{
    [Fact]
    public void CompletesOnlyAfterAddressedExchangeAndClosing()
    {
        FormalQsoLifecycle lifecycle = new("XX0TEST", "XX1TEST");

        Assert.Null(lifecycle.ObserveConfirmedExchange(
            "XX0TEST DE XX1TEST UR RST 579 BK",
            "XX1TEST DE XX0TEST R UR RST 599 BK"));
        FormalQsoCompletion? completed = lifecycle.ObserveConfirmedExchange(
            "XX0TEST DE XX1TEST TU 73 SK",
            "XX1TEST DE XX0TEST TU 73 SK");

        Assert.NotNull(completed);
        Assert.Equal("599", completed.RstSent);
        Assert.Equal("579", completed.RstReceived);
        Assert.Null(lifecycle.ObserveConfirmedExchange(
            "XX0TEST DE XX1TEST TU 73 SK",
            "XX1TEST DE XX0TEST TU 73 SK"));
    }

    [Theory]
    [InlineData("599", "579", "599", "579")]
    [InlineData("5NN", "57N", "599", "579")]
    [InlineData("RST 5NN", "RST 57N", "599", "579")]
    public void AcceptsCommonBareAndNAbbreviatedRst(
        string sentRst,
        string receivedRst,
        string expectedSent,
        string expectedReceived)
    {
        FormalQsoLifecycle lifecycle = new("XX0TEST", "XX1TEST");

        Assert.Null(lifecycle.ObserveConfirmedExchange(
            $"XX0TEST DE XX1TEST {receivedRst} BK",
            $"XX1TEST DE XX0TEST {sentRst} BK"));
        FormalQsoCompletion? completed = lifecycle.ObserveConfirmedExchange(
            "XX0TEST DE XX1TEST 73 SK",
            "XX1TEST DE XX0TEST 73 SK");

        Assert.Equal(expectedSent, completed?.RstSent);
        Assert.Equal(expectedReceived, completed?.RstReceived);
    }

    [Fact]
    public void DoesNotTreatUnaddressedChatNumberAsFormalExchange()
    {
        FormalQsoLifecycle lifecycle = new("XX0TEST", "XX1TEST");

        Assert.Null(lifecycle.ObserveConfirmedExchange(
            "WX 599 HPA TU 73",
            "XX1TEST DE XX0TEST TU 73 SK"));
        Assert.Null(lifecycle.ObserveConfirmedExchange(
            "XX0TEST DE XX1TEST TU 73 SK",
            "XX1TEST DE XX0TEST TU 73 SK"));
    }

    [Fact]
    public void AcceptsShortConfirmedLocalTurnsInsideEstablishedSession()
    {
        FormalQsoLifecycle lifecycle = new("XX0TEST", "XX1TEST");

        Assert.Null(lifecycle.ObserveConfirmedExchange(
            "XX0TEST DE XX1TEST UR RST 579 BK",
            "R 5NN"));
        FormalQsoCompletion? completion = lifecycle.ObserveConfirmedExchange(
            "XX0TEST DE XX1TEST TU 73 SK",
            "TU 73");

        Assert.NotNull(completion);
        Assert.Equal("599", completion.RstSent);
        Assert.Equal("579", completion.RstReceived);
    }
}
