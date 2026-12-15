using CWCopilot.Agent;
using CWCopilot.AI;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class StationAiContextTests
{
    [Fact]
    public void ContinuationKeepsOnlyCurrentCorrespondentBandAndConfirmedTurnsWithoutDuplicatingPendingRx()
    {
        DateTimeOffset start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        StationSessionExchange[] turns =
        [
            new(1, start.AddMinutes(-2), true, "XX0TEST DE XX1TEST OLD BK", true, 14_060_000),
            new(2, start.AddSeconds(-1), true, "CQ DE", true, 14_060_000),
            new(3, start, true, "XX1TEST K", true, 14_060_000),
            new(4, start.AddSeconds(1), false, "XX1TEST DE XX0TEST K", true, 14_060_000),
            new(5, start.AddSeconds(2), true, "XX0TEST DE XX2TEST OTHER BK", true, 14_060_000),
            new(6, start.AddSeconds(3), true, "XX0TEST DE XX1TEST OTHER BAND BK", true, 7_030_000),
            new(7, start.AddSeconds(4), false, "XX1TEST DE XX0TEST UNCONFIRMED BK", false, 14_060_000),
            new(8, start.AddSeconds(5), true, "XX0TEST DE XX1TEST RST", true, 14_060_000),
            new(9, start.AddSeconds(6), true, "579 BK", true, 14_060_000)
        ];
        StationSessionSnapshot snapshot = new("synthetic", 1, AgentRunMode.AiRobot, StationSessionRunState.Paused,
            "AwaitingExchange", "paused", "XX1TEST", "", null, null, start, null, false, turns, []);
        StationAiContinuation context = StationAiContext.Build(snapshot, "XX0TEST", "XX1TEST", 14_060_000);
        Assert.Collection(context.History,
            first => { Assert.Equal(AiConversationRole.RemoteOperator, first.Role); Assert.Equal("CQ DE XX1TEST K", first.Text); },
            second => Assert.Equal("XX1TEST DE XX0TEST K", second.Text));
        Assert.Equal("XX0TEST DE XX1TEST RST 579 BK", context.PendingReceivedText);
        Assert.Null(StationAiContext.Build(snapshot, "XX0TEST", "XX1TEST", 14_060_000, boundary: 8).PendingReceivedText);
        Assert.Null(StationAiContext.Build(snapshot, "XX0TEST", "XX1TEST", 14_060_000, now: start.AddMinutes(6)).PendingReceivedText);
        Assert.Null(StationAiContext.Build(snapshot, "XX0TEST", "XX1TEST", 14_060_000,
            tones: new Dictionary<long, double> { [8] = 550, [9] = 710 }).PendingReceivedText);
        Assert.Empty(StationAiContext.Build(snapshot, "XX0TEST", "XX2TEST", 14_060_000).History);
        Assert.Null(StationAiContext.Build(snapshot with { QsoStartedAtUtc = null }, "XX0TEST", "XX1TEST", 14_060_000).PendingReceivedText);
    }
}
