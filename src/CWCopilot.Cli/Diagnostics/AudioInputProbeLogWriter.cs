using System.Globalization;
using System.Text;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;

namespace CWCopilot.Cli.Diagnostics;

public static class AudioInputProbeLogWriter
{
    public static async Task<string> WriteAsync(
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        AudioDeviceInfo device,
        TimeSpan requestedDuration,
        WasapiInputProbeResult? result,
        CwToneAnalysisResult? toneAnalysis,
        CwAudioDecodeResult? decodeResult,
        string? waveFilePath,
        string? error,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(outputDirectory);
        string fileName = $"cwcopilot-audio-probe-{startedAt:yyyyMMddTHHmmssZ}.log";
        string filePath = Path.Combine(outputDirectory, fileName);

        await using FileStream stream = new(
            filePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using StreamWriter writer = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        await writer.WriteLineAsync("CWCopilot WASAPI input probe").ConfigureAwait(false);
        await writer.WriteLineAsync(
                "PRIVATE: do not add this file or WAV recording to Git or public issue trackers.")
            .ConfigureAwait(false);
        await writer.WriteLineAsync("RF TX/PTT: unavailable in this command").ConfigureAwait(false);
        await writer.WriteLineAsync($"Started UTC: {startedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Completed UTC: {completedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Device: {device.DisplayName}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Default input: {device.IsDefault}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Requested duration: {requestedDuration.TotalSeconds:0.###} s")
            .ConfigureAwait(false);
        await writer.WriteLineAsync(
                $"WAV file: {(waveFilePath is null ? "none" : Path.GetFileName(waveFilePath))}")
            .ConfigureAwait(false);

        await writer.WriteLineAsync().ConfigureAwait(false);
        if (result is null || error is not null)
        {
            await writer.WriteLineAsync("Result: FAIL").ConfigureAwait(false);
            await writer.WriteLineAsync($"Error: {error ?? "unknown"}").ConfigureAwait(false);
        }
        else
        {
            await writer.WriteLineAsync("Result: PASS").ConfigureAwait(false);
            await writer.WriteLineAsync(
                    $"Format: {result.SampleRate} Hz, {result.Channels} ch, {result.BitsPerSample} bit, {result.Encoding}")
                .ConfigureAwait(false);
            await writer.WriteLineAsync($"Captured duration: {result.CapturedDuration.TotalSeconds:0.###} s")
                .ConfigureAwait(false);
            await writer.WriteLineAsync($"Bytes recorded: {result.BytesRecorded}").ConfigureAwait(false);
            await writer.WriteLineAsync($"Samples analyzed: {result.Signal.SampleCount}").ConfigureAwait(false);
            await writer.WriteLineAsync($"Peak: {FormatDbfs(result.Signal.PeakDbfs)} dBFS")
                .ConfigureAwait(false);
            await writer.WriteLineAsync($"RMS: {FormatDbfs(result.Signal.RmsDbfs)} dBFS")
                .ConfigureAwait(false);
            await writer.WriteLineAsync(
                    $"Clipped samples: {result.Signal.ClippedSampleCount} ({result.Signal.ClippedPercent:0.######}%)")
                .ConfigureAwait(false);
            if (toneAnalysis is not null)
            {
                await writer.WriteLineAsync(
                        $"CW tone: {(toneAnalysis.HasStableTone ? "DETECTED" : "not detected")}")
                    .ConfigureAwait(false);
                await writer.WriteLineAsync(
                        $"Dominant tone: {toneAnalysis.DominantFrequency:0.0} Hz, " +
                        $"SNR {toneAnalysis.DominantToneSnrDb:0.00} dB")
                    .ConfigureAwait(false);
                await writer.WriteLineAsync(
                        $"Stable tone frames: {toneAnalysis.StableToneFrameFraction:P1}")
                    .ConfigureAwait(false);
            }

            if (decodeResult is not null)
            {
                await writer.WriteLineAsync(
                        $"CW decode: {(decodeResult.HasCwSignal ? "DECODED" : "no decodable signal")}")
                    .ConfigureAwait(false);
                if (decodeResult.HasCwSignal)
                {
                    await writer.WriteLineAsync($"CW speed: {decodeResult.WordsPerMinute:0.0} WPM")
                        .ConfigureAwait(false);
                    await writer.WriteLineAsync($"CW text: {decodeResult.Text}").ConfigureAwait(false);
                }
            }
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        return filePath;
    }

    private static string FormatDbfs(double value) =>
        double.IsNegativeInfinity(value)
            ? "-inf"
            : value.ToString("0.00", CultureInfo.InvariantCulture);
}
