using System.Diagnostics;
using CWCopilot.Audio.Signal;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CWCopilot.Audio.Diagnostics;

public static class WasapiInputProbe
{
    private static readonly Guid PcmSubFormat =
        new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid IeeeFloatSubFormat =
        new("00000003-0000-0010-8000-00AA00389B71");

    public static async Task<WasapiInputProbeResult> RunAsync(
        WasapiInputProbeOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        string? directory = Path.GetDirectoryName(options.WaveFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using MMDeviceEnumerator enumerator = new();
        using MMDevice device = enumerator.GetDevice(options.DeviceId);
        using WasapiCapture capture = new(device);

        WaveFormat format = capture.WaveFormat;
        AudioSampleEncoding encoding = GetSampleEncoding(format);
        AudioSignalStatistics statistics = new();
        long bytesRecorded = 0;
        TaskCompletionSource<Exception?> stopped = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        await using FileStream waveStream = new(
            options.WaveFilePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.SequentialScan);
        using WaveFileWriter waveWriter = new(waveStream, format);

        capture.DataAvailable += (_, eventArgs) =>
        {
            waveWriter.Write(eventArgs.Buffer, 0, eventArgs.BytesRecorded);
            bytesRecorded += eventArgs.BytesRecorded;
            float[] samples = PcmSampleDecoder.Decode(
                eventArgs.Buffer.AsSpan(0, eventArgs.BytesRecorded),
                format.BitsPerSample,
                encoding);
            statistics.Add(samples);
        };
        capture.RecordingStopped += (_, eventArgs) => stopped.TrySetResult(eventArgs.Exception);

        Stopwatch stopwatch = Stopwatch.StartNew();
        capture.StartRecording();
        try
        {
            await Task.Delay(options.Duration, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            capture.StopRecording();
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                .ConfigureAwait(false);
            stopwatch.Stop();
        }

        Exception? recordingException = await stopped.Task.ConfigureAwait(false);
        if (recordingException is not null)
        {
            throw new InvalidOperationException("WASAPI recording failed.", recordingException);
        }

        waveWriter.Flush();
        return new WasapiInputProbeResult(
            format.SampleRate,
            format.Channels,
            format.BitsPerSample,
            encoding,
            stopwatch.Elapsed,
            bytesRecorded,
            statistics.GetSnapshot());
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
