using CWCopilot.Agent;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class StationSessionInfrastructureTests
{
    [Fact]
    public void TransferringToStationRevokesClientTokenAndCannotInterruptAnExistingTransmission()
    {
        OperatorLeaseManager leases = new(TimeProvider.System);
        OperatorLeaseResponse original = leases.Acquire("synthetic operator", 300);
        using AgentTransmissionGuard guard = new(leases, TimeProvider.System);
        using (AgentTransmissionGuard.Transmission sending = guard.Begin(original.LeaseToken, CancellationToken.None))
        {
            Assert.Throws<InvalidOperationException>(() => guard.TransferToAutomation(original.LeaseToken));
            Assert.True(leases.IsOwner(original.LeaseToken));
            Assert.False(sending.Cancellation.IsCancellationRequested);
        }
        OperatorLeaseResponse station = guard.TransferToAutomation(original.LeaseToken);
        Assert.NotEqual(original.LeaseToken, station.LeaseToken);
        Assert.False(leases.IsOwner(original.LeaseToken));
        Assert.Throws<UnauthorizedAccessException>(() => leases.Renew(original.LeaseToken, 300));
        Assert.False(leases.Release(original.LeaseToken));
        Assert.True(leases.IsOwner(station.LeaseToken));
    }

    [Fact]
    public void StopBetweenStartValidationAndRegistrationPreventsAutomationFromStarting()
    {
        AgentAutomationCancellation cancellation = new();
        long validated = cancellation.Generation;
        cancellation.Cancel();
        using CancellationTokenSource source = new();
        using (cancellation.Register(source, validated)) Assert.True(source.IsCancellationRequested);
        using CancellationTokenSource fresh = new();
        using (cancellation.Register(fresh, cancellation.Generation))
        {
            Assert.False(fresh.IsCancellationRequested);
            cancellation.Cancel();
            Assert.True(fresh.IsCancellationRequested);
        }
        cancellation.Cancel();
    }

    [Fact]
    public async Task SessionSubscriptionIsNotStarvedByVisualizationFrames()
    {
        AgentEventHub hub = new(TimeProvider.System);
        bool overflow = false;
        await using IAsyncEnumerator<AgentEvent> stream = hub.SubscribeSessionEvents(() => overflow = true).GetAsyncEnumerator();
        Task<bool> first = stream.MoveNextAsync().AsTask();
        hub.Publish(AgentEventType.CwDecoded, "synthetic RX", 1, new("CQ DE XX1TEST K", 700, 20, 25));
        Assert.True(await first);
        for (int i = 0; i < 10_000; i++) hub.Publish(AgentEventType.AudioVisualizationUpdated, "frame", 1);
        hub.Publish(AgentEventType.QsoLogged, "synthetic QSO", 2);
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal(AgentEventType.QsoLogged, stream.Current.Type);
        Assert.False(overflow);
    }

    [Fact]
    public async Task CriticalEventOverflowIsExplicitAndImmediatelySignalsStop()
    {
        AgentEventHub hub = new(TimeProvider.System);
        bool overflow = false;
        await using IAsyncEnumerator<AgentEvent> stream = hub.SubscribeSessionEvents(() => overflow = true).GetAsyncEnumerator();
        Task<bool> first = stream.MoveNextAsync().AsTask();
        hub.Publish(AgentEventType.CwDecoded, "synthetic RX", 1, new("CQ DE XX1TEST K", 700, 20, 25));
        Assert.True(await first);
        for (int i = 0; i < 513; i++) hub.Publish(AgentEventType.CwDecoded, "synthetic RX", 1, new("CQ DE XX1TEST K", 700, 20, 25));
        Assert.True(overflow);
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            while (await stream.MoveNextAsync()) { }
        });
    }

    [Fact]
    public async Task FailingOverflowCallbackDoesNotStopAudioPublisher()
    {
        AgentEventHub hub = new(TimeProvider.System);
        await using IAsyncEnumerator<AgentEvent> stream = hub.SubscribeSessionEvents(
            static () => throw new InvalidOperationException("synthetic callback failure")).GetAsyncEnumerator();
        Task<bool> first = stream.MoveNextAsync().AsTask();
        hub.Publish(AgentEventType.CwDecoded, "synthetic RX", 1);
        Assert.True(await first);
        for (int i = 0; i < 513; i++) hub.Publish(AgentEventType.CwDecoded, "synthetic RX", 1);
        Assert.Equal(AgentEventType.AudioVisualizationUpdated,
            hub.Publish(AgentEventType.AudioVisualizationUpdated, "synthetic frame", 1).Type);
    }
}
