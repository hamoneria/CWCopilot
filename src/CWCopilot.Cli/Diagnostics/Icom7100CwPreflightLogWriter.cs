using System.Globalization;
using System.Text;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Cli.Diagnostics;

public static class Icom7100CwPreflightLogWriter
{
    public static async Task<string> WriteAsync(
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        string portName,
        int baudRate,
        IReadOnlyList<CivTrafficRecord> traffic,
        Icom7100CwState? state,
        string? error,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(outputDirectory);
        string filePath = Path.Combine(
            outputDirectory,
            $"cwcopilot-ic7100-cw-preflight-{startedAt:yyyyMMddTHHmmssZ}.log");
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

        await writer.WriteLineAsync("CWCopilot IC-7100 CW read-only preflight")
            .ConfigureAwait(false);
        await writer.WriteLineAsync(
                "PRIVATE: do not add this file to Git or public issue trackers.")
            .ConfigureAwait(false);
        await writer.WriteLineAsync("CI-V write commands: none").ConfigureAwait(false);
        await writer.WriteLineAsync("CW command 17: not sent").ConfigureAwait(false);
        await writer.WriteLineAsync("RF TX/PTT: unavailable").ConfigureAwait(false);
        await writer.WriteLineAsync("Serial DTR/RTS: disabled").ConfigureAwait(false);
        await writer.WriteLineAsync($"Started UTC: {startedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Completed UTC: {completedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Port: {portName}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Baud: {baudRate}").ConfigureAwait(false);
        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync("CAT traffic:").ConfigureAwait(false);
        foreach (CivTrafficRecord record in traffic)
        {
            await writer.WriteLineAsync(
                    $"{record.Timestamp:O} {record.Direction}: {ToHex(record.Bytes.Span)}")
                .ConfigureAwait(false);
        }

        await writer.WriteLineAsync().ConfigureAwait(false);
        if (state is null)
        {
            await writer.WriteLineAsync("Result: FAIL").ConfigureAwait(false);
            await writer.WriteLineAsync($"Error: {error ?? "unknown"}").ConfigureAwait(false);
        }
        else
        {
            await writer.WriteLineAsync("Result: PASS").ConfigureAwait(false);
            await writer.WriteLineAsync($"Frequency: {state.Frequency}").ConfigureAwait(false);
            await writer.WriteLineAsync($"Mode: {state.Mode.Mode}").ConfigureAwait(false);
            await writer.WriteLineAsync($"Filter: {state.Mode.Filter}").ConfigureAwait(false);
            await writer.WriteLineAsync($"Break-In: {state.BreakInMode}").ConfigureAwait(false);
            await writer.WriteLineAsync($"Key speed raw level: {state.KeySpeedLevel}")
                .ConfigureAwait(false);
            await writer.WriteLineAsync($"RF power raw level: {state.RfPowerLevel}")
                .ConfigureAwait(false);
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        return filePath;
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
