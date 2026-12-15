using CWCopilot.Agent;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class AgentEventHubTests
{
    [Fact]
    public async Task ConcurrentPublicationsCannotOvertakeAnEarlierSequence()
    {
        using PausedFirstTimestamp clock = new();
        AgentEventHub hub = new(clock);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        await using var subscriber = hub.Subscribe(timeout.Token).GetAsyncEnumerator(timeout.Token);
        Task<bool> firstRead = subscriber.MoveNextAsync().AsTask();
        Task<AgentEvent> first = Task.Factory.StartNew(
            () => hub.Publish(AgentEventType.StatusChanged, "Synthetic first", 1),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(clock.Entered.Wait(TimeSpan.FromSeconds(2)));
        using ManualResetEventSlim secondEntered = new();
        Task<AgentEvent> second = Task.Factory.StartNew(() =>
        {
            secondEntered.Set();
            return hub.Publish(AgentEventType.StatusChanged, "Synthetic second", 2);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            Assert.True(secondEntered.Wait(TimeSpan.FromSeconds(2)));
            await Task.WhenAny(second, Task.Delay(100, timeout.Token));
            Assert.False(second.IsCompleted);
        }
        finally
        {
            clock.Release.Set();
            await Task.WhenAll(first, second).WaitAsync(timeout.Token);
        }
        Assert.True(await firstRead.WaitAsync(timeout.Token));
        Assert.Equal(1, subscriber.Current.Sequence);
        Assert.True(await subscriber.MoveNextAsync());
        Assert.Equal(2, subscriber.Current.Sequence);
    }

    private sealed class PausedFirstTimestamp : TimeProvider, IDisposable
    {
        private int _calls;
        public ManualResetEventSlim Entered { get; } = new();
        public ManualResetEventSlim Release { get; } = new();
        public override DateTimeOffset GetUtcNow()
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                Entered.Set();
                if (!Release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Synthetic publish timeout.");
            }
            return DateTimeOffset.UnixEpoch;
        }
        public void Dispose() { Entered.Dispose(); Release.Dispose(); }
    }

    [Fact]
    public async Task ObserversReceiveTheSameNewMessageWithoutReplayingOldCw()
    {
        AgentEventHub hub = new(TimeProvider.System);
        hub.Publish(AgentEventType.CwDecoded, "Synthetic earlier CW", 1,
            new("XX0TEST", 700, 20, 30, 14_060_000));
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        await using var first = hub.Subscribe(timeout.Token).GetAsyncEnumerator(timeout.Token);
        await using var second = hub.Subscribe(timeout.Token).GetAsyncEnumerator(timeout.Token);
        Task<bool> readFirst = first.MoveNextAsync().AsTask();
        Task<bool> readSecond = second.MoveNextAsync().AsTask();
        AgentEvent current = hub.Publish(AgentEventType.CwDecoded, "Synthetic current CW", 2,
            new("XX1TEST", 700, 20, 30, 14_060_000));
        Assert.True(await readFirst);
        Assert.True(await readSecond);
        Assert.Equal(current, first.Current);
        Assert.Equal(current, second.Current);
    }

    [Fact]
    public async Task PublishesOrderedEventsToActiveSubscriber()
    {
        AgentEventHub hub = new(TimeProvider.System);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(5));
        await using IAsyncEnumerator<AgentEvent> enumerator = hub.Subscribe(cancellation.Token)
            .GetAsyncEnumerator(cancellation.Token);
        Task<bool> firstMove = enumerator.MoveNextAsync().AsTask();
        await Task.Yield();

        AgentEvent published = hub.Publish(
            AgentEventType.StatusChanged,
            "Synthetic status update",
            statusRevision: 2);

        Assert.True(await firstMove);
        Assert.Equal(published, enumerator.Current);
        Assert.Equal(1, published.Sequence);
    }
}
