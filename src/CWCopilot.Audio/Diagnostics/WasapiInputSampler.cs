using CWCopilot.Audio.Signal;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CWCopilot.Audio.Diagnostics;

public sealed class WasapiInputSampler : IAsyncDisposable
{
    private static readonly Guid PcmSubFormat =
        new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid IeeeFloatSubFormat =
        new("00000003-0000-0010-8000-00AA00389B71");

    private readonly MMDeviceEnumerator _enumerator;
    private readonly MMDevice _device;
    private readonly WasapiCapture _capture;
    private readonly WaveFormat _format;
    private readonly AudioSampleEncoding _encoding;
    private readonly TaskCompletionSource<Exception?> _stopped = new(
        TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ContinuousPcmBuffer _samples;
    private int _capturing;
    private bool _started;
    private bool _disposed;
    public long BufferGeneration => _samples.Generation;

    public WasapiInputSampler(string deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        _enumerator = new MMDeviceEnumerator();
        try
        {
            _device = _enumerator.GetDevice(deviceId);
            try
            {
                _capture = new WasapiCapture(_device);
                _format = _capture.WaveFormat;
                _encoding = GetSampleEncoding(_format);
                _samples = new(_format.SampleRate, _format.Channels, TimeSpan.FromSeconds(2));
                _capture.DataAvailable += OnDataAvailable;
                _capture.RecordingStopped += OnRecordingStopped;
            }
            catch
            {
                _device.Dispose();
                throw;
            }
        }
        catch
        {
            _enumerator.Dispose();
            throw;
        }
    }

    public async Task StartAsync(
        TimeSpan warmupDuration,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            throw new InvalidOperationException("WASAPI sampler is already started.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(warmupDuration, TimeSpan.Zero);
        _started = true;
        _capture.StartRecording();
        await Task.Delay(warmupDuration, cancellationToken).ConfigureAwait(false);
        ThrowIfRecordingStopped();
        _samples.Clear();
    }

    public async Task<WasapiSampleBlock> CaptureAsync(
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_started)
        {
            throw new InvalidOperationException("WASAPI sampler is not started.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        if (Interlocked.Exchange(ref _capturing, 1) != 0)
            throw new InvalidOperationException("Another WASAPI sample capture is active.");

        try
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(duration + TimeSpan.FromSeconds(2));
            try
            {
                WasapiSampleBlock block;
                if (duration <= TimeSpan.FromSeconds(2))
                    block = await _samples.ReadAsync(duration, deadline.Token).ConfigureAwait(false);
                else
                {
                    // Диагностический захват может запрашивать несколько секунд; кольцо остаётся ограниченным.
                    List<float> accumulated = [];
                    bool discontinuity = false;
                    TimeSpan remaining = duration;
                    while (remaining > TimeSpan.Zero)
                    {
                        TimeSpan part = remaining < TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1);
                        WasapiSampleBlock next = await _samples.ReadAsync(part, deadline.Token).ConfigureAwait(false);
                        accumulated.AddRange(next.Samples);
                        discontinuity |= next.Discontinuity;
                        remaining -= part;
                    }
                    block = new(_format.SampleRate, _format.Channels, accumulated.ToArray(), discontinuity);
                }
                ThrowIfRecordingStopped();
                return block;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Аудиовход не доставил новые данные.");
            }
        }
        finally
        {
            Volatile.Write(ref _capturing, 0);
        }
    }

    public void DiscardBufferedAudio() => _samples.Clear();

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _samples.Complete();
        try
        {
            if (_started && !_stopped.Task.IsCompleted)
            {
                _capture.StopRecording();
                _ = await _stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            _capture.Dispose();
            _device.Dispose();
            _enumerator.Dispose();
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs eventArgs)
    {
        long generation = _samples.Generation;
        float[] decoded = PcmSampleDecoder.Decode(
            eventArgs.Buffer.AsSpan(0, eventArgs.BytesRecorded),
            _format.BitsPerSample,
            _encoding);
        _samples.Append(decoded, generation);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs eventArgs)
    {
        _stopped.TrySetResult(eventArgs.Exception);
        _samples.Complete();
    }

    private void ThrowIfRecordingStopped()
    {
        if (!_stopped.Task.IsCompleted)
        {
            return;
        }

        Exception? exception = _stopped.Task.GetAwaiter().GetResult();
        throw new InvalidOperationException("WASAPI recording stopped unexpectedly.", exception);
    }

    private static AudioSampleEncoding GetSampleEncoding(WaveFormat format)
    {
        if (format.Encoding == WaveFormatEncoding.Pcm)
        {
            return AudioSampleEncoding.PcmInteger;
        }

        if (format.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            return AudioSampleEncoding.IeeeFloat;
        }

        if (format.Encoding == WaveFormatEncoding.Extensible && format is WaveFormatExtensible extensible)
        {
            if (extensible.SubFormat == PcmSubFormat)
            {
                return AudioSampleEncoding.PcmInteger;
            }

            if (extensible.SubFormat == IeeeFloatSubFormat)
            {
                return AudioSampleEncoding.IeeeFloat;
            }
        }

        throw new NotSupportedException(
            $"Unsupported WASAPI format: {format.Encoding}, {format.BitsPerSample} bit.");
    }
}
