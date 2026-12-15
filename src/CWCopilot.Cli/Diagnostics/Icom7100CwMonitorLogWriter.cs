using System.Globalization;
using System.Text;
using CWCopilot.Audio.Discovery;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Cli.Diagnostics;

public static class Icom7100CwMonitorLogWriter
{
    public static async Task<string> WriteAsync(
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        string portName,
        int baudRate,
        AudioDeviceInfo device,
        TimeSpan duration,
        IReadOnlyList<CivTrafficRecord> traffic,
        Icom7100ReceiveState? initialState,
        Icom7100ReceiveState? configuredState,
        AudioCwMonitorExecution? audio,
        bool restoreSucceeded,
        string? error,
        string? restoreError,
        string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        string path = Path.Combine(
            outputDirectory,
            $"cwcopilot-ic7100-cw-monitor-{startedAt:yyyyMMddTHHmmssZ}.log");
        await using StreamWriter writer = new(
            path,
            append: false,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteLineAsync("CWCopilot IC-7100 streaming receive monitor")
            .ConfigureAwait(false);
        await writer.WriteLineAsync(
                "PRIVATE: do not publish CAT data or received text without review.")
            .ConfigureAwait(false);
        await writer.WriteLineAsync("RF TX/PTT/CW keying: unavailable in this command")
            .ConfigureAwait(false);
        await writer.WriteLineAsync("Serial DTR/RTS: disabled").ConfigureAwait(false);
        await writer.WriteLineAsync($"Started UTC: {startedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Completed UTC: {completedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Port: {portName}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Baud: {baudRate}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Audio device: {device.DisplayName}").ConfigureAwait(false);
        await writer.WriteLineAsync(
                $"Requested duration: {duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s")
            .ConfigureAwait(false);
        await writer.WriteLineAsync($"Initial state: {FormatState(initialState)}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Configured state: {FormatState(configuredState)}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Audio log: {FileNameOrNone(audio?.LogPath)}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Messages: {audio?.Messages.Count ?? 0}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Restore: {(restoreSucceeded ? "PASS" : "FAIL")}")
            .ConfigureAwait(false);
        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync("CAT traffic:").ConfigureAwait(false);
        foreach (CivTrafficRecord record in traffic)
        {
            await writer.WriteLineAsync(
                    $"{record.Timestamp:O} {record.Direction}: {Convert.ToHexString(record.Bytes.Span)}")
                .ConfigureAwait(false);
        }

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync(
                error is null && restoreSucceeded && audio?.Success == true
                    ? "Result: PASS"
                    : "Result: FAIL")
            .ConfigureAwait(false);
        if (error is not null)
        {
            await writer.WriteLineAsync($"Error: {error}").ConfigureAwait(false);
        }

        if (restoreError is not null)
        {
            await writer.WriteLineAsync($"Restore error: {restoreError}").ConfigureAwait(false);
        }

        return path;
    }

    private static string FormatState(Icom7100ReceiveState? state) =>
        state is null
            ? "unavailable"
            : $"{state.Frequency}, {state.Mode.Mode}, filter {state.Mode.Filter}, SQL {state.SquelchLevel}";

    private static string FileNameOrNone(string? path) =>
        path is null ? "none" : Path.GetFileName(path);
}
