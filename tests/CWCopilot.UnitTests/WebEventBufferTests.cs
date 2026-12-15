using CWCopilot.Contracts;
using CWCopilot.Web;

namespace CWCopilot.UnitTests;

public sealed class WebEventBufferTests
{
    [Fact]
    public async Task SnapshotRetainsNewestThousandEventsInStrictNewestFirstOrder()
    {
        const int eventCount = 1_001;
        WebOperatorSessionTests.FakeAgentClient agent = new()
        {
            EventsToWatch = Enumerable.Range(1, eventCount)
                .Select(sequence => new AgentEvent(
                    sequence,
                    DateTimeOffset.UnixEpoch.AddSeconds(sequence),
                    AgentEventType.StatusChanged,
                    $"Synthetic event {sequence}",
                    sequence))
                .ToArray()
        };
        using WebEventBuffer buffer = new(agent);
        await buffer.StartAsync(CancellationToken.None);

        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            while (buffer.GetSnapshot() is not { Count: 1_000 } current ||
                   current[0].Sequence != eventCount)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
            }

            IReadOnlyList<WebTimelineEvent> snapshot = buffer.GetSnapshot();
            Assert.Equal(1_000, snapshot.Count);
            Assert.Equal(
                Enumerable.Range(2, 1_000).Reverse().Select(static value => (long)value),
                snapshot.Select(static item => item.Sequence));
            Assert.Equal(1_001, snapshot[0].Sequence);
            Assert.Equal(2, snapshot[^1].Sequence);
            Assert.DoesNotContain(snapshot, static item => item.Sequence == 1);
        }
        finally
        {
            await buffer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task TransientEventTimeoutReconnectsWithoutStoppingBuffer()
    {
        WebOperatorSessionTests.FakeAgentClient agent = new()
        {
            FailFirstEventWatch = true,
            EventToWatch = new AgentEvent(
                23,
                DateTimeOffset.UnixEpoch,
                AgentEventType.StatusChanged,
                "Synthetic recovered event",
                4)
        };
        using WebEventBuffer buffer = new(agent);
        await buffer.StartAsync(CancellationToken.None);

        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            while (buffer.GetSnapshot().Count == 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
            }

            WebTimelineEvent item = Assert.Single(buffer.GetSnapshot());
            Assert.Equal(23, item.Sequence);
            Assert.True(agent.WatchCalls >= 2);
        }
        finally
        {
            await buffer.StopAsync(CancellationToken.None);
        }
    }
}
