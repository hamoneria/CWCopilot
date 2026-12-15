using System.Text;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Discovery;

namespace CWCopilot.Cli.Diagnostics;

public static class AudioCwMonitorLogWriter
{
    public static async Task<string> WriteAsync(
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        AudioDeviceInfo device,
        TimeSpan requestedDuration,
        IReadOnlyList<CwAudioDecodeResult> messages,
        bool wasCancelled,
        string? error,
        string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        string path = Path.Combine(
            outputDirectory,
            $"cwcopilot-cw-monitor-{startedAt:yyyyMMddTHHmmssZ}.log");
        await using StreamWriter writer = new(
            path,
            append: false,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteLineAsync("CWCopilot streaming CW monitor").ConfigureAwait(false);
        await writer.WriteLineAsync(
                "PRIVATE: decoded traffic may contain real callsigns; do not publish this log.")
            .ConfigureAwait(false);
        await writer.WriteLineAsync("RF TX/PTT/CW keying: unavailable in this command")
            .ConfigureAwait(false);
        await writer.WriteLineAsync($"Started UTC: {startedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Completed UTC: {completedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Device: {device.DisplayName}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Requested duration: {requestedDuration.TotalSeconds:0.###} s")
            .ConfigureAwait(false);
        await writer.WriteLineAsync($"Messages: {messages.Count}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Stopped by user: {wasCancelled}").ConfigureAwait(false);
        foreach (CwAudioDecodeResult message in messages)
        {
            await writer.WriteLineAsync(
                    $"[{message.StartOffset:mm\\:ss\\.fff}] " +
                    $"{message.WordsPerMinute:0.0} WPM, {message.ToneFrequency:0} Hz: {message.Text}")
                .ConfigureAwait(false);
        }

        await writer.WriteLineAsync(error is null ? "Result: PASS" : "Result: FAIL")
            .ConfigureAwait(false);
        if (error is not null)
        {
            await writer.WriteLineAsync($"Error: {error}").ConfigureAwait(false);
        }

        return path;
    }
}
