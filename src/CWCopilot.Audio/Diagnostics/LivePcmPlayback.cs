using NAudio.Wave;

namespace CWCopilot.Audio.Diagnostics;

public sealed class LivePcmPlayback : IDisposable
{
    private readonly IWavePlayer _player;
    private readonly BufferedWaveProvider _buffer;
    private bool _disposed;

    public LivePcmPlayback(IWavePlayer? player = null, int sampleRate = 16000)
    {
        _player = player ?? new WaveOutEvent { DesiredLatency = 100, NumberOfBuffers = 2 };
        _buffer = new BufferedWaveProvider(new WaveFormat(sampleRate, 16, 1))
        {
            BufferDuration = TimeSpan.FromSeconds(1),
            DiscardOnBufferOverflow = true,
            ReadFully = true
        };
        try { _player.Init(_buffer); }
        catch { _player.Dispose(); throw; }
    }

    public double BufferedMilliseconds => _buffer.BufferedDuration.TotalMilliseconds;
    public float Volume { get => _player.Volume; set => _player.Volume = Math.Clamp(value, 0, 1); }

    public void Push(byte[] pcm16, bool discontinuity = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(pcm16);
        if (pcm16.Length % 2 != 0) throw new ArgumentException("Неполный PCM16 кадр.", nameof(pcm16));
        // При сетевой задержке возвращаемся к живому эфиру, не догоняем старый звук секундами.
        if (discontinuity || _buffer.BufferedDuration > TimeSpan.FromMilliseconds(250)) _buffer.ClearBuffer();
        _buffer.AddSamples(pcm16, 0, pcm16.Length);
        if (_player.PlaybackState != PlaybackState.Playing) _player.Play();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _player.Stop(); }
        finally { _player.Dispose(); }
    }
}
