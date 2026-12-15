using CWCopilot.Domain.Qso;

namespace CWCopilot.UnitTests;

public sealed class CqMessageParserTests
{
    [Theory]
    [InlineData("XX2TEST DE XX1TEST XX1TEST K")]
    [InlineData("XX2TEST DE XX1TEST QSO XX0TEST BK")]
    [InlineData("XX2TEST DE XX1TEST XX1TEST K XX0TEST DE XX1TEST XX1TEST K")]
    [InlineData("XX0TEST DE XX0TEST XX1TEST K")]
    [InlineData("XX0TEST DE RST579 BK XX2TEST DE XX1TEST K")]
    public void ExplicitRecipientAndSenderCannotBeReplacedByCallsignFromAnotherPart(string text)
    {
        Assert.False(CqMessageParser.TryGetRemoteStation(text, "XX0TEST", out string? remote));
        Assert.Null(remote);
    }

    [Theory]
    [InlineData("XX0TEST DE XX1TEST XX1TEST K")]
    [InlineData("XX0TEST XX1TEST K")]
    [InlineData("XX1TEST XX0TEST BK")]
    public void ProperDirectedAndLegacyCallsChooseTheSender(string text)
    {
        Assert.True(CqMessageParser.TryGetRemoteStation(text, "XX0TEST", out string? remote));
        Assert.Equal("XX1TEST", remote);
    }

    [Theory]
    [InlineData("CQ CQ DE XX1TEST XX1TEST K")]
    [InlineData("CQ XX1TEST XX1TEST K")]
    public void GeneralCallsRemainRecognized(string text)
    {
        Assert.True(CqMessageParser.TryGetCallingStation(text, out string? remote));
        Assert.Equal("XX1TEST", remote);
    }

    [Fact]
    public void DirectedMessageMentioningCqIsNotAGeneralCall() =>
        Assert.False(CqMessageParser.TryGetCallingStation("XX2TEST DE XX1TEST CQ XX0TEST K", out _));

    [Fact]
    public void FindsRemoteStationOnlyInAddressedMessage()
    {
        bool found = CqMessageParser.TryGetRemoteStation(
            "XX0TEST DE XX1TEST WX BK",
            "XX0TEST",
            out string? remote);

        Assert.True(found);
        Assert.Equal("XX1TEST", remote);
    }

    [Fact]
    public void DoesNotTreatUnaddressedCqAsAiChatMessage()
    {
        bool found = CqMessageParser.TryGetRemoteStation(
            "CQ CQ DE XX1TEST K",
            "XX0TEST",
            out string? remote);

        Assert.False(found);
        Assert.Null(remote);
    }

    [Fact]
    public void SkipsRstLikeTokenWhenFindingRemoteStation()
    {
        bool found = CqMessageParser.TryGetRemoteStation(
            "XX0TEST RST579 DE XX1TEST BK",
            "XX0TEST",
            out string? remote);

        Assert.True(found);
        Assert.Equal("XX1TEST", remote);
    }
}
