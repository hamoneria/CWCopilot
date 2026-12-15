using NAudio.Wave;

namespace CWCopilot.Audio.Diagnostics;

public sealed class PcmWaveRecorder : IDisposable
{
    private readonly WaveFileWriter _writer;
    private readonly int _sampleRate;
    private long _frames;
    private bool _disposed;

    public PcmWaveRecorder(string filePath, int sampleRate = 16000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _sampleRate = sampleRate;
        _writer = new WaveFileWriter(filePath, new WaveFormat(sampleRate, 16, 1));
    }

    public TimeSpan Duration => TimeSpan.FromSeconds(_frames / (double)_sampleRate);

    public void Append(byte[] pcm16)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(pcm16);
        if (pcm16.Length % 2 != 0) throw new ArgumentException("Неполный PCM16 кадр.", nameof(pcm16));
        _writer.Write(pcm16, 0, pcm16.Length);
        _frames += pcm16.Length / 2;
    }

    public void AppendSilence(TimeSpan duration)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (duration <= TimeSpan.Zero) return;
        long frames = checked((long)(duration.TotalSeconds * _sampleRate));
        byte[] silence = new byte[32_000];
        while (frames > 0)
        {
            int count = (int)Math.Min(frames, silence.Length / 2);
            _writer.Write(silence, 0, count * 2);
            _frames += count;
            frames -= count;
        }
    }

    public void Flush() => _writer.Flush();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _writer.Dispose();
    }
}
