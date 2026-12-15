using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;

namespace CWCopilot.Web;

public sealed class WebEventBuffer(IAgentApiClient agent) : BackgroundService
{
    // A complete CW QSO can emit several hundred status/audio events in
    // addition to the operator-significant TX/RX/log events. Keep enough
    // history for the Web client to reconstruct the whole exchange.
    private const int Capacity = 1_000;
    private readonly object _sync = new();
    private readonly List<WebTimelineEvent> _events = [];
    private readonly ConcurrentDictionary<Guid, Channel<WebTimelineEvent>> _subscribers = new();

    public IReadOnlyList<WebTimelineEvent> GetSnapshot()
    {
        lock (_sync)
        {
            return _events.ToArray();
        }
    }

    public async IAsyncEnumerable<WebTimelineEvent> Subscribe(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guid id = Guid.NewGuid();
        Channel<WebTimelineEvent> channel = Channel.CreateBounded<WebTimelineEvent>(
            new BoundedChannelOptions(64)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
        if (!_subscribers.TryAdd(id, channel))
        {
            throw new InvalidOperationException("Could not register Web event subscriber.");
        }

        try
        {
            await foreach (WebTimelineEvent item in channel.Reader.ReadAllAsync(cancellationToken)
                               .ConfigureAwait(false))
            {
                yield return item;
            }
        }
        finally
        {
            _subscribers.TryRemove(id, out _);
            channel.Writer.TryComplete();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await foreach (AgentEvent agentEvent in agent.WatchEventsAsync(stoppingToken)
                                   .ConfigureAwait(false))
                {
                    Add(agentEvent);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                // A transport timeout or interrupted relay is transient. Reconnect below.
            }
            catch (Exception exception) when (
                exception is HttpRequestException or JsonException or InvalidDataException)
            {
                // A malformed or incomplete relay response must not stop the Web host.
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private void Add(AgentEvent agentEvent)
    {
        WebTimelineEvent item = new(
            agentEvent.Sequence,
            agentEvent.TimestampUtc,
            agentEvent.Type.ToString(),
            agentEvent.Message,
            agentEvent.DecodedCw?.Text,
            agentEvent.DecodedCw?.ToneFrequencyHz,
            agentEvent.DecodedCw?.WordsPerMinute);
        lock (_sync)
        {
            _events.Insert(0, item);
            if (_events.Count > Capacity)
            {
                _events.RemoveRange(Capacity, _events.Count - Capacity);
            }
        }
        foreach (Channel<WebTimelineEvent> subscriber in _subscribers.Values)
        {
            subscriber.Writer.TryWrite(item);
        }
    }
}

public sealed record WebTimelineEvent(
    long Sequence,
    DateTimeOffset TimestampUtc,
    string Type,
    string Message,
    string? DecodedText,
    double? ToneFrequencyHz,
    double? WordsPerMinute);
