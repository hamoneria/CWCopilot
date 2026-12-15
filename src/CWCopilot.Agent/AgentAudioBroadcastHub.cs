using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Signal;
using CWCopilot.Contracts;

namespace CWCopilot.Agent;

public sealed class AgentAudioBroadcastHub(TimeProvider clock)
{
    private readonly ConcurrentDictionary<Guid, Channel<AgentAudioPcmFrame>> _subscribers = new();
    private Pcm16StreamEncoder? _encoder;
    private int _sampleRate;
    private int _channels;
    private long _sequence;

    public void Publish(WasapiSampleBlock block)
    {
        if (_subscribers.IsEmpty) { _encoder = null; return; }
        bool discontinuity = block.Discontinuity || _encoder is null || _sampleRate != block.SampleRate || _channels != block.Channels;
        if (discontinuity)
        {
            _sampleRate = block.SampleRate;
            _channels = block.Channels;
            _encoder = new(block.SampleRate, block.Channels);
        }
        byte[] pcm = _encoder!.Push(block.Samples);
        if (pcm.Length == 0) return;
        AgentAudioPcmFrame frame = new(Interlocked.Increment(ref _sequence), clock.GetUtcNow(), 16000, 1, pcm, discontinuity);
        foreach (Channel<AgentAudioPcmFrame> channel in _subscribers.Values) channel.Writer.TryWrite(frame);
    }

    public async IAsyncEnumerable<AgentAudioPcmFrame> Subscribe([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guid id = Guid.NewGuid();
        Channel<AgentAudioPcmFrame> channel = Channel.CreateBounded<AgentAudioPcmFrame>(new BoundedChannelOptions(4)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true
        });
        _subscribers[id] = channel;
        try
        {
            await foreach (AgentAudioPcmFrame frame in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false)) yield return frame;
        }
        finally
        {
            _subscribers.TryRemove(id, out _);
            channel.Writer.TryComplete();
        }
    }
}
