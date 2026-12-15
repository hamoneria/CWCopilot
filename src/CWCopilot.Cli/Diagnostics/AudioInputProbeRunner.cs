using System.Runtime.InteropServices;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;

namespace CWCopilot.Cli.Diagnostics;

public sealed class AudioInputProbeRunner(TimeProvider timeProvider) : IAudioInputProbeRunner
{
    public async Task<AudioInputProbeExecution> RunAsync(
        AudioDeviceInfo device,
        TimeSpan duration,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        DateTimeOffset startedAt = timeProvider.GetUtcNow();
        string wavePath = Path.Combine(
            outputDirectory,
            $"cwcopilot-audio-{startedAt:yyyyMMddTHHmmssZ}.wav");
        WasapiInputProbeResult? result = null;
        CwToneAnalysisResult? toneAnalysis = null;
        CwAudioDecodeResult? decodeResult = null;
        string? error = null;

        try
        {
            result = await WasapiInputProbe.RunAsync(
                    new WasapiInputProbeOptions(device.Id, duration, wavePath),
                    cancellationToken)
                .ConfigureAwait(false);
            toneAnalysis = WaveFileCwAnalyzer.Analyze(wavePath);
            decodeResult = WaveFileCwDecoder.Decode(wavePath);
        }
        catch (Exception exception) when (IsRecoverableAudioException(exception))
        {
            error = $"{exception.GetType().Name}: {DiagnosticTextSanitizer.Sanitize(exception.Message)}";
        }

        DateTimeOffset completedAt = timeProvider.GetUtcNow();
        string? existingWavePath = File.Exists(wavePath) ? wavePath : null;
        string logPath = await AudioInputProbeLogWriter.WriteAsync(
                startedAt,
                completedAt,
                device,
                duration,
                result,
                toneAnalysis,
                decodeResult,
                existingWavePath,
                error,
                outputDirectory,
                cancellationToken)
            .ConfigureAwait(false);

        bool success = result is not null && toneAnalysis is not null && error is null;
        return new AudioInputProbeExecution(
            success,
            logPath,
            existingWavePath,
            result,
            toneAnalysis,
            error,
            decodeResult);
    }

    private static bool IsRecoverableAudioException(Exception exception) =>
        exception is ArgumentException or
            COMException or
            InvalidOperationException or
            IOException or
            NotSupportedException or
            TimeoutException or
            UnauthorizedAccessException;
}
