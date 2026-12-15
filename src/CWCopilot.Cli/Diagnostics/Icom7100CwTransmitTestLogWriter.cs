using System.Globalization;
using System.Text;
using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Cli.Diagnostics;

public static class Icom7100CwTransmitTestLogWriter
{
    public static async Task<string> WriteAsync(
        Icom7100CwTransmitScenario scenario,
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        string portName,
        int baudRate,
        RadioFrequency testFrequency,
        string message,
        int wordsPerMinute,
        int testRfPowerLevel,
        IReadOnlyList<CivTrafficRecord> traffic,
        Icom7100CwState? initial,
        Icom7100CwState? configured,
        Icom7100CwState? restored,
        bool restoreSucceeded,
        bool wasCancelled,
        string? error,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(outputDirectory);
        string filePrefix = scenario == Icom7100CwTransmitScenario.Manual
            ? "cwcopilot-ic7100-cw-send"
            : "cwcopilot-ic7100-cw-transmit-test";
        string filePath = Path.Combine(
            outputDirectory,
            $"{filePrefix}-{startedAt:yyyyMMddTHHmmssZ}.log");
        await using FileStream stream = new(
            filePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using StreamWriter writer = new(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        string title = scenario == Icom7100CwTransmitScenario.Manual
            ? "CWCopilot IC-7100 manual CW transmission"
            : "CWCopilot IC-7100 controlled CW transmit test";
        await writer.WriteLineAsync(title)
            .ConfigureAwait(false);
        await writer.WriteLineAsync(
                "PRIVATE: contains a real callsign and CAT trace; do not publish this file.")
            .ConfigureAwait(false);
        await writer.WriteLineAsync($"Started UTC: {startedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Completed UTC: {completedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Port: {portName}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Baud: {baudRate}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Transmit frequency: {testFrequency}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Message: {message}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Speed: {wordsPerMinute} WPM").ConfigureAwait(false);
        await writer.WriteLineAsync($"RF power raw level: {testRfPowerLevel}/255")
            .ConfigureAwait(false);
        await WriteStateAsync(writer, "Initial", initial).ConfigureAwait(false);
        await WriteStateAsync(writer, "Configured", configured).ConfigureAwait(false);
        await WriteStateAsync(writer, "Restored", restored).ConfigureAwait(false);
        await writer.WriteLineAsync($"Restore: {(restoreSucceeded ? "PASS" : "FAIL")}")
            .ConfigureAwait(false);
        await writer.WriteLineAsync($"Cancelled: {wasCancelled}").ConfigureAwait(false);

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync("CAT traffic:").ConfigureAwait(false);
        foreach (CivTrafficRecord record in traffic)
        {
            await writer.WriteLineAsync(
                    $"{record.Timestamp:O} {record.Direction}: {ToHex(record.Bytes.Span)}")
                .ConfigureAwait(false);
        }

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync(error is null ? "Result: PASS" : "Result: FAIL")
            .ConfigureAwait(false);
        if (error is not null)
        {
            await writer.WriteLineAsync($"Error: {error}").ConfigureAwait(false);
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        return filePath;
    }

    private static async Task WriteStateAsync(
        TextWriter writer,
        string label,
        Icom7100CwState? state)
    {
        if (state is null)
        {
            await writer.WriteLineAsync($"{label} state: unavailable").ConfigureAwait(false);
            return;
        }

        await writer.WriteLineAsync(
                $"{label} state: {state.Frequency}, {state.Mode.Mode}/FIL{state.Mode.Filter}, " +
                $"Break-In {state.BreakInMode}, key speed {state.KeySpeedLevel}, " +
                $"RF power {state.RfPowerLevel}")
            .ConfigureAwait(false);
    }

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
