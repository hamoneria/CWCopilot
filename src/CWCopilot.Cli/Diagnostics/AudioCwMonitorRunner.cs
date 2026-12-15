using System.ComponentModel;
using System.Runtime.InteropServices;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;

namespace CWCopilot.Cli.Diagnostics;

public sealed class AudioCwMonitorRunner(TimeProvider timeProvider) : IAudioCwMonitorRunner
{
    private static readonly TimeSpan WarmupDuration = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan CaptureBlockDuration = TimeSpan.FromSeconds(5);

    public async Task<AudioCwMonitorExecution> RunAsync(
        AudioDeviceInfo device,
        TimeSpan duration,
        string outputDirectory,
        Func<CwAudioDecodeResult, ValueTask>? onMessage = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        DateTimeOffset startedAt = timeProvider.GetUtcNow();
        List<CwAudioDecodeResult> messages = [];
        string? error = null;
        bool wasCancelled = false;
        CwStreamingDecoder? decoder = null;
        try
        {
            await using WasapiInputSampler sampler = new(device.Id);
            await sampler.StartAsync(WarmupDuration, cancellationToken).ConfigureAwait(false);
            TimeSpan captured = TimeSpan.Zero;
            while (captured < duration)
            {
                TimeSpan blockDuration = duration - captured < CaptureBlockDuration
                    ? duration - captured
                    : CaptureBlockDuration;
                WasapiSampleBlock block = await sampler.CaptureAsync(blockDuration, cancellationToken)
                    .ConfigureAwait(false);
                decoder ??= new CwStreamingDecoder(block.SampleRate, block.Channels);
                await PublishAsync(
                        decoder.Push(block.Samples),
                        messages,
                        onMessage)
                    .ConfigureAwait(false);
                captured += TimeSpan.FromSeconds(
                    block.Samples.Length / (double)(block.SampleRate * block.Channels));
            }

            if (decoder is not null)
            {
                await PublishAsync(decoder.Complete(), messages, onMessage).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            if (exception is OperationCanceledException)
            {
                wasCancelled = true;
                if (decoder is not null)
                {
                    await PublishAsync(decoder.Complete(), messages, onMessage).ConfigureAwait(false);
                }
            }
            else
            {
                error = $"{exception.GetType().Name}: {DiagnosticTextSanitizer.Sanitize(exception.Message)}";
            }
        }

        DateTimeOffset completedAt = timeProvider.GetUtcNow();
        string logPath = await AudioCwMonitorLogWriter.WriteAsync(
                startedAt,
                completedAt,
                device,
                duration,
                messages,
                wasCancelled,
                error,
                outputDirectory)
            .ConfigureAwait(false);
        return new AudioCwMonitorExecution(error is null, logPath, messages, error, wasCancelled);
    }

    private static async Task PublishAsync(
        IReadOnlyList<CwAudioDecodeResult> decoded,
        List<CwAudioDecodeResult> messages,
        Func<CwAudioDecodeResult, ValueTask>? onMessage)
    {
        foreach (CwAudioDecodeResult message in decoded)
        {
            messages.Add(message);
            if (onMessage is not null)
            {
                await onMessage(message).ConfigureAwait(false);
            }
        }
    }

    private static bool IsRecoverable(Exception exception) =>
        exception is ArgumentException or
            COMException or
            InvalidOperationException or
            IOException or
            NotSupportedException or
            OperationCanceledException or
            TimeoutException or
            UnauthorizedAccessException or
            Win32Exception;
}
