using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CWCopilot.Contracts;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.Agent;

public sealed class AgentEventHub(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<Guid, EventSubscriber> _subscribers = new();
    private readonly Queue<AgentEvent> _recentDecoded = new();
    private readonly ConcurrentDictionary<Guid, SessionSubscriber> _sessionSubscribers = new();
    private readonly object _publishSync = new();
    private long _sequence;
    private DateTimeOffset? _lastActivity;
    private DateTimeOffset? _lastBusyNotice;

    public bool IsChannelBusy(TimeSpan silence)
    {
        lock (_publishSync)
            return _lastActivity is { } last && timeProvider.GetUtcNow() - last < silence;
    }

    public AgentEvent Publish(
        AgentEventType type,
        string message,
        long statusRevision,
        AgentDecodedCwMessage? decodedCw = null,
        AgentAudioVisualizationFrame? audioVisualization = null,
        string? code = null,
        AgentLogbookEntry? loggedQso = null,
        AgentCwReceptionFrame? cwReception = null,
        AgentDecodedCwMessage? uncertainCw = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        AgentEvent agentEvent;
        List<Action>? overflowCallbacks = null;
        lock (_publishSync)
        {
            agentEvent = new(
                ++_sequence,
                timeProvider.GetUtcNow(),
                type,
                message,
                statusRevision,
                decodedCw,
                audioVisualization,
                code ?? AgentEventCodes.For(type),
                loggedQso,
                cwReception,
                uncertainCw);
            // Робот получает только короткие извещения о занятости, без спектра и предварительного текста.
            bool boundary = type == AgentEventType.StopRequested || code == CwReceiveGuard.BoundaryCode;
            if (boundary) _recentDecoded.Clear();
            bool busy = CwReceiveGuard.IsBusy(agentEvent);
            if (busy) _lastActivity = agentEvent.TimestampUtc;
            bool notifyBusy = busy && type != AgentEventType.CwDecoded && (_lastBusyNotice is null ||
                agentEvent.TimestampUtc - _lastBusyNotice >= TimeSpan.FromMilliseconds(250));
            if (notifyBusy) _lastBusyNotice = agentEvent.TimestampUtc;
            if (type == AgentEventType.CwDecoded && decodedCw is { Confidence: >= 0.65 })
            {
                _recentDecoded.Enqueue(agentEvent);
                while (_recentDecoded.Count > 64 || _recentDecoded.TryPeek(out AgentEvent? oldest) &&
                    oldest.TimestampUtc < agentEvent.TimestampUtc.AddSeconds(-10)) _recentDecoded.Dequeue();
            }
            foreach ((Guid id, EventSubscriber subscriber) in _subscribers)
            {
                AgentEvent delivery = agentEvent;
                if (subscriber.RobotOnly && !IsRobotEvent(type) && !boundary)
                {
                    if (!notifyBusy) continue;
                    delivery = new(agentEvent.Sequence, agentEvent.TimestampUtc, AgentEventType.StatusChanged,
                        "CW activity", statusRevision, Code: CwReceiveGuard.BusyCode);
                }
                if (!subscriber.Channel.Writer.TryWrite(delivery) && subscriber.RobotOnly && _subscribers.TryRemove(id, out _))
                {
                    while (subscriber.Channel.Reader.TryRead(out _)) { }
                    subscriber.Channel.Writer.TryComplete(new IOException("Переполнена очередь событий автомата; продолжение передачи запрещено."));
                }
            }
            if (boundary || type is AgentEventType.CwDecoded or AgentEventType.QsoLogged or AgentEventType.StopRequested or AgentEventType.CwTransmitStarted)
            {
                foreach ((Guid id, SessionSubscriber subscriber) in _sessionSubscribers)
                {
                    if (subscriber.Channel.Writer.TryWrite(agentEvent)) continue;
                    if (!_sessionSubscribers.TryRemove(id, out _)) continue;
                    subscriber.Channel.Writer.TryComplete(new IOException("Переполнена очередь событий сессии станции."));
                    (overflowCallbacks ??= []).Add(subscriber.OnOverflow);
                }
            }

        }
        if (overflowCallbacks is not null)
            foreach (Action callback in overflowCallbacks)
            {
                try { callback(); }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // Канал уже закрыт с ошибкой: сбой callback не должен останавливать издателя аудио.
                }
            }
        return agentEvent;
    }

    /// <summary>Критические события не конкурируют с аудиокадрами; переполнение явно останавливает потребителя.</summary>
    public async IAsyncEnumerable<AgentEvent> SubscribeSessionEvents(Action onOverflow,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onOverflow);
        Guid id = Guid.NewGuid();
        Channel<AgentEvent> channel = Channel.CreateBounded<AgentEvent>(new BoundedChannelOptions(512)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        _sessionSubscribers.TryAdd(id, new(channel, onOverflow));
        try
        {
            await foreach (AgentEvent item in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false)) yield return item;
        }
        finally
        {
            _sessionSubscribers.TryRemove(id, out _);
            channel.Writer.TryComplete();
        }
    }

    private sealed record SessionSubscriber(Channel<AgentEvent> Channel, Action OnOverflow);
    private sealed record EventSubscriber(Channel<AgentEvent> Channel, bool RobotOnly);
    private static bool IsRobotEvent(AgentEventType type) => type is AgentEventType.CwDecoded or AgentEventType.StopRequested
        or AgentEventType.Error or AgentEventType.QsoRobotDisarmed or AgentEventType.QsoLogged or AgentEventType.CwTransmitStarted;

    public IAsyncEnumerable<AgentEvent> Subscribe(CancellationToken cancellationToken = default) =>
        Subscribe(false, null, cancellationToken);

    public async IAsyncEnumerable<AgentEvent> Subscribe(bool robotOnly, DateTimeOffset? replayDecodedAfter,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guid id = Guid.NewGuid();
        Channel<AgentEvent> channel = Channel.CreateBounded<AgentEvent>(
            new BoundedChannelOptions(128)
            {
                FullMode = robotOnly ? BoundedChannelFullMode.Wait : BoundedChannelFullMode.DropOldest,
                SingleReader = !robotOnly,
                SingleWriter = false
            });
        lock (_publishSync)
        {
            if (robotOnly && replayDecodedAfter is { } requested)
            {
                DateTimeOffset cutoff = timeProvider.GetUtcNow().AddSeconds(-10);
                if (requested > cutoff) cutoff = requested;
                foreach (AgentEvent previous in _recentDecoded)
                    if (previous.TimestampUtc > cutoff) channel.Writer.TryWrite(previous);
            }
            if (!_subscribers.TryAdd(id, new(channel, robotOnly)))
                throw new InvalidOperationException("Could not register Agent event subscriber.");
        }

        try
        {
            await foreach (AgentEvent agentEvent in channel.Reader.ReadAllAsync(cancellationToken)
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
