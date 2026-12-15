using System.Globalization;
using System.Text;
using CWCopilot.Audio.Discovery;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Cli.Diagnostics;

public static class Icom7100ReceiveAudioProbeLogWriter
{
    public static async Task<string> WriteAsync(
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        string portName,
        int baudRate,
        AudioDeviceInfo device,
        TimeSpan requestedDuration,
        IReadOnlyList<CivTrafficRecord> traffic,
        Icom7100ReceiveState? initialState,
        Icom7100ReceiveState? configuredState,
        IReadOnlyList<Icom7100CwScanPoint> scanPoints,
        string? scanWaveFilePath,
        AudioInputProbeExecution? audio,
        bool restoreSucceeded,
        string? error,
        string? restoreError,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(outputDirectory);
        string fileName = $"cwcopilot-ic7100-receive-audio-{startedAt:yyyyMMddTHHmmssZ}.log";
        string filePath = Path.Combine(outputDirectory, fileName);

        await using FileStream stream = new(
            filePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using StreamWriter writer = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        await writer.WriteLineAsync("CWCopilot IC-7100 automated receive audio probe")
            .ConfigureAwait(false);
        await writer.WriteLineAsync(
                "PRIVATE: do not add this file or WAV recording to Git or public issue trackers.")
            .ConfigureAwait(false);
        await writer.WriteLineAsync("RF TX/PTT/CW keying: unavailable in this command")
            .ConfigureAwait(false);
        await writer.WriteLineAsync(
                "Allowed CAT writes: frequency (0x05), mode (0x06), squelch level (0x14/0x03)")
            .ConfigureAwait(false);
        await writer.WriteLineAsync("Serial DTR/RTS: disabled").ConfigureAwait(false);
        await writer.WriteLineAsync($"Started UTC: {startedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Completed UTC: {completedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Port: {portName}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Baud: {baudRate}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Audio device: {device.DisplayName}").ConfigureAwait(false);
        await writer.WriteLineAsync(
                $"Requested duration: {requestedDuration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s")
            .ConfigureAwait(false);
        await writer.WriteLineAsync($"Initial state: {FormatState(initialState)}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Configured state: {FormatState(configuredState)}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Restore: {(restoreSucceeded ? "PASS" : "FAIL")}")
            .ConfigureAwait(false);
        await writer.WriteLineAsync($"Audio log: {FileNameOrNone(audio?.LogPath)}").ConfigureAwait(false);
        await writer.WriteLineAsync($"WAV file: {FileNameOrNone(audio?.WaveFilePath)}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Scan WAV file: {FileNameOrNone(scanWaveFilePath)}")
            .ConfigureAwait(false);

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync("Audio tone scan:").ConfigureAwait(false);
        if (scanPoints.Count == 0)
        {
            await writer.WriteLineAsync("- not completed").ConfigureAwait(false);
        }
        else
        {
            foreach (Icom7100CwScanPoint point in scanPoints)
            {
                await writer.WriteLineAsync(
                        $"- {point.Frequency}: tone " +
                        $"{point.Analysis.DominantFrequency.ToString("0.0", CultureInfo.InvariantCulture)} Hz, " +
                        $"SNR {point.Analysis.DominantToneSnrDb.ToString("0.00", CultureInfo.InvariantCulture)} dB, " +
                        $"stable {point.Analysis.StableToneFrameFraction.ToString("P1", CultureInfo.InvariantCulture)}, " +
                        $"detected {point.Analysis.HasStableTone}")
                    .ConfigureAwait(false);
            }
        }

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync("CAT traffic:").ConfigureAwait(false);
        foreach (CivTrafficRecord record in traffic)
        {
            await writer.WriteLineAsync(
                    $"{record.Timestamp:O} {record.Direction}: {ToHex(record.Bytes.Span)}")
                .ConfigureAwait(false);
        }

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync(
                error is null && restoreSucceeded && audio?.Success == true ? "Result: PASS" : "Result: FAIL")
            .ConfigureAwait(false);
        if (error is not null)
        {
            await writer.WriteLineAsync($"Error: {error}").ConfigureAwait(false);
        }

        if (restoreError is not null)
        {
            await writer.WriteLineAsync($"Restore error: {restoreError}").ConfigureAwait(false);
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        return filePath;
    }

    private static string FormatState(Icom7100ReceiveState? state) =>
        state is null
            ? "unavailable"
            : $"{state.Frequency}, {state.Mode.Mode}, filter {state.Mode.Filter}, SQL {state.SquelchLevel}";

    private static string FileNameOrNone(string? path) =>
        path is null ? "none" : Path.GetFileName(path);

    private static string ToHex(ReadOnlySpan<byte> bytes)
    {
        StringBuilder builder = new(bytes.Length * 3);
        for (int index = 0; index < bytes.Length; index++)
        {
            if (index > 0)
            {
                builder.Append(' ');
            }

            builder.Append(bytes[index].ToString("X2", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }
}
