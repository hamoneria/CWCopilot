using CWCopilot.Agent;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class RobotEventReplayTests
{
    [Fact]
    public async Task RobotReplaysOnlyFreshConfidentDecodedCwThenContinuesWithOrderedLiveEvents()
    {
        AdjustableClock clock = new();
        AgentEventHub hub = new(clock);
        hub.Publish(AgentEventType.CwDecoded, "old synthetic RX", 0, new("CQ DE XX0TEST K", 700, 20, 30));
        DateTimeOffset baseline = clock.Now;
        clock.Now = clock.Now.AddMilliseconds(1);
        hub.Publish(AgentEventType.CwDecoded, "before STOP", 0, new("CQ DE XX3TEST K", 700, 20, 30));
        hub.Publish(AgentEventType.StopRequested, "old STOP must not replay", 0);
        AgentEvent retained = hub.Publish(AgentEventType.CwDecoded, "fresh synthetic RX", 0, new("CQ DE XX1TEST K", 700, 20, 30));
        hub.Publish(AgentEventType.CwDecoded, "uncertain synthetic RX", 0, new("CQ DE XX2TEST K", 700, 20, 30, Confidence: 0.2));
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        await using var stream = hub.Subscribe(true, baseline, timeout.Token).GetAsyncEnumerator(timeout.Token);
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal(retained.Sequence, stream.Current.Sequence);
        Task<bool> next = stream.MoveNextAsync().AsTask();
        for (int i = 0; i < 10_000; i++) hub.Publish(AgentEventType.AudioVisualizationUpdated, "synthetic frame", 0);
        AgentEvent live = hub.Publish(AgentEventType.StopRequested, "new STOP", 0);
        Assert.True(await next);
        Assert.Equal(live.Sequence, stream.Current.Sequence);
    }

    [Fact]
    public async Task ReplayExpiresAndCannotResurrectAnOldCq()
    {
        AdjustableClock clock = new();
        AgentEventHub hub = new(clock);
        hub.Publish(AgentEventType.CwDecoded, "old synthetic RX", 0, new("CQ DE XX0TEST K", 700, 20, 30));
        clock.Now = clock.Now.AddSeconds(11);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        await using var stream = hub.Subscribe(true, DateTimeOffset.UnixEpoch, timeout.Token).GetAsyncEnumerator(timeout.Token);
        Task<bool> next = stream.MoveNextAsync().AsTask();
        AgentEvent live = hub.Publish(AgentEventType.CwDecoded, "fresh synthetic RX", 0, new("CQ DE XX1TEST K", 700, 20, 30));
        Assert.True(await next);
        Assert.Equal(live.Sequence, stream.Current.Sequence);
    }

    [Fact]
    public async Task CriticalOverflowDiscardsStaleBacklogAndImmediatelyEndsRobotStreamWithError()
    {
        AgentEventHub hub = new(TimeProvider.System);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        await using var stream = hub.Subscribe(true, null, timeout.Token).GetAsyncEnumerator(timeout.Token);
        Task<bool> first = stream.MoveNextAsync().AsTask();
        hub.Publish(AgentEventType.CwDecoded, "synthetic RX", 0, new("CQ DE XX1TEST K", 700, 20, 30));
        Assert.True(await first);
        for (int i = 0; i < 129; i++) hub.Publish(AgentEventType.CwDecoded, "synthetic RX", 0, new("CQ DE XX1TEST K", 700, 20, 30));
        await Assert.ThrowsAsync<IOException>(async () => await stream.MoveNextAsync());
    }

    private sealed class AdjustableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
