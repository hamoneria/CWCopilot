namespace CWCopilot.Audio.Diagnostics;

/// <summary>Непрерывный ограниченный буфер: обработка предыдущего блока не теряет входящее аудио.</summary>
public sealed class ContinuousPcmBuffer
{
    private readonly object _sync = new();
    private readonly float[] _samples;
    private readonly int _sampleRate;
    private readonly int _channels;
    private int _start;
    private int _count;
    private bool _discontinuity;
    private bool _completed;
    private long _generation;
    private TaskCompletionSource _changed = NewSignal();
    public long Generation { get { lock (_sync) return _generation; } }

    public ContinuousPcmBuffer(int sampleRate, int channels, TimeSpan capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(capacity, TimeSpan.Zero);
        _sampleRate = sampleRate;
        _channels = channels;
        _samples = new float[checked(Math.Max(1, (int)Math.Ceiling(capacity.TotalSeconds * sampleRate)) * channels)];
    }

    public void Append(ReadOnlySpan<float> samples, long? expectedGeneration = null)
    {
        if (samples.Length % _channels != 0) throw new ArgumentException("Неполный PCM кадр.", nameof(samples));
        if (samples.Length == 0) return;
        TaskCompletionSource changed;
        lock (_sync)
        {
            if (_completed || expectedGeneration is long expected && expected != _generation) return;
            if (samples.Length >= _samples.Length)
            {
                _discontinuity |= _count > 0 || samples.Length > _samples.Length;
                samples[^_samples.Length..].CopyTo(_samples);
                _start = 0;
                _count = _samples.Length;
            }
            else
            {
                int overflow = Math.Max(0, _count + samples.Length - _samples.Length);
                _start = (_start + overflow) % _samples.Length;
                _count -= overflow;
                _discontinuity |= overflow > 0;
                int end = (_start + _count) % _samples.Length;
                int first = Math.Min(samples.Length, _samples.Length - end);
                samples[..first].CopyTo(_samples.AsSpan(end));
                samples[first..].CopyTo(_samples);
                _count += samples.Length;
            }
            changed = _changed;
            _changed = NewSignal();
        }
        changed.TrySetResult();
    }

    public async Task<WasapiSampleBlock> ReadAsync(TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        int length = checked(Math.Max(1, (int)Math.Round(duration.TotalSeconds * _sampleRate)) * _channels);
        if (length > _samples.Length) throw new ArgumentOutOfRangeException(nameof(duration));
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task changed;
            lock (_sync)
            {
                if (_completed) throw new InvalidOperationException("Захват аудио завершён.");
                if (_count >= length)
                {
                    float[] result = new float[length];
                    int first = Math.Min(length, _samples.Length - _start);
                    _samples.AsSpan(_start, first).CopyTo(result);
                    _samples.AsSpan(0, length - first).CopyTo(result.AsSpan(first));
                    _start = (_start + length) % _samples.Length;
                    _count -= length;
                    bool discontinuity = _discontinuity;
                    _discontinuity = false;
                    return new(_sampleRate, _channels, result, discontinuity, _generation);
                }
                changed = _changed.Task;
            }
            await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Clear()
    {
        lock (_sync) { _start = 0; _count = 0; _discontinuity = false; _generation++; }
    }

    public void Complete()
    {
        TaskCompletionSource changed;
        lock (_sync) { _completed = true; changed = _changed; }
        changed.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
