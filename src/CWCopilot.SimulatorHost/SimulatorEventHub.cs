using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CWCopilot.Contracts;

namespace CWCopilot.SimulatorHost;

public sealed class SimulatorEventHub(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<Guid, Channel<AgentEvent>> _subscribers = new();
    private long _sequence;

    public AgentEvent Publish(
        AgentEventType type,
        string message,
        long statusRevision,
        AgentDecodedCwMessage? decodedCw = null,
        AgentAudioVisualizationFrame? audioVisualization = null,
        AgentLogbookEntry? loggedQso = null,
        string? code = null)
    {
        AgentEvent agentEvent = new(
            Interlocked.Increment(ref _sequence),
            timeProvider.GetUtcNow(),
            type,
            message,
            statusRevision,
            decodedCw,
            audioVisualization,
            code ?? AgentEventCodes.For(type),
            loggedQso);
        foreach (Channel<AgentEvent> subscriber in _subscribers.Values)
        {
            subscriber.Writer.TryWrite(agentEvent);
        }

        return agentEvent;
    }

    public async IAsyncEnumerable<AgentEvent> Subscribe(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guid id = Guid.NewGuid();
        Channel<AgentEvent> channel = Channel.CreateBounded<AgentEvent>(
            new BoundedChannelOptions(128)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
        if (!_subscribers.TryAdd(id, channel))
        {
            throw new InvalidOperationException("Could not register simulation subscriber.");
        }

        try
        {
            await foreach (AgentEvent agentEvent in channel.Reader
                .ReadAllAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                yield return agentEvent;
            }
        }
        finally
        {
            _subscribers.TryRemove(id, out _);
            channel.Writer.TryComplete();
        }
    }
}
