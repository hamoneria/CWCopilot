using System.Globalization;
using System.Text;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Cli.Diagnostics;

public static class Icom7100ProbeLogWriter
{
    public static async Task<string> WriteAsync(
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        string portName,
        int baudRate,
        IReadOnlyList<CivTrafficRecord> traffic,
        Icom7100ProbeResult? result,
        string? error,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(outputDirectory);
        string fileName = $"cwcopilot-ic7100-probe-{startedAt:yyyyMMddTHHmmssZ}.log";
        string filePath = Path.Combine(outputDirectory, fileName);

        await using FileStream stream = new(
            filePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using StreamWriter writer = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        await writer.WriteLineAsync("CWCopilot IC-7100 read-only hardware probe")
            .ConfigureAwait(false);
        await writer.WriteLineAsync(
                "PRIVATE: do not add this file to Git or public issue trackers.")
            .ConfigureAwait(false);
        await writer.WriteLineAsync("RF TX/PTT: unavailable in this command").ConfigureAwait(false);
        await writer.WriteLineAsync("Serial DTR: disabled").ConfigureAwait(false);
        await writer.WriteLineAsync("Serial RTS: disabled").ConfigureAwait(false);
        await writer.WriteLineAsync($"Started UTC: {startedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Completed UTC: {completedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Port: {portName}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Baud: {baudRate}").ConfigureAwait(false);

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync("CAT traffic:").ConfigureAwait(false);
        if (traffic.Count == 0)
        {
            await writer.WriteLineAsync("- none").ConfigureAwait(false);
        }
        else
        {
            foreach (CivTrafficRecord record in traffic)
            {
                await writer.WriteLineAsync(
                        $"{record.Timestamp:O} {record.Direction}: {ToHex(record.Bytes.Span)}")
                    .ConfigureAwait(false);
            }
        }

        await writer.WriteLineAsync().ConfigureAwait(false);
        if (result is not null)
        {
            await writer.WriteLineAsync("Result: PASS").ConfigureAwait(false);
            await writer.WriteLineAsync($"Frequency: {result.Frequency}").ConfigureAwait(false);
            await writer.WriteLineAsync($"Mode: {result.Mode}").ConfigureAwait(false);
        }
        else
        {
            await writer.WriteLineAsync("Result: FAIL").ConfigureAwait(false);
            await writer.WriteLineAsync($"Error: {error ?? "unknown"}").ConfigureAwait(false);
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
