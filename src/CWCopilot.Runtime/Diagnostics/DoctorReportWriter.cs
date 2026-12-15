using System.Text;

namespace CWCopilot.Runtime.Diagnostics;

public static class DoctorReportWriter
{
    public static async Task<string> WriteAsync(
        DoctorReport report,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        Directory.CreateDirectory(outputDirectory);
        string fileName = $"cwcopilot-doctor-{report.GeneratedAt:yyyyMMddTHHmmssZ}.log";
        string filePath = Path.Combine(outputDirectory, fileName);

        await using FileStream stream = new(
            filePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using StreamWriter writer = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        await writer.WriteLineAsync("CWCopilot diagnostic report").ConfigureAwait(false);
        await writer.WriteLineAsync(
                "PRIVATE: do not add this file to Git or public issue trackers.")
            .ConfigureAwait(false);
        await writer.WriteLineAsync($"Generated UTC: {report.GeneratedAt:O}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Application: {report.ApplicationVersion}").ConfigureAwait(false);
        await writer.WriteLineAsync($"OS: {report.OperatingSystem}").ConfigureAwait(false);
        await writer.WriteLineAsync($"Process architecture: {report.ProcessArchitecture}")
            .ConfigureAwait(false);
        await writer.WriteLineAsync($"Runtime: {report.Runtime}").ConfigureAwait(false);

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync("Checks:").ConfigureAwait(false);
        foreach (DoctorCheck check in report.Checks)
        {
            await writer.WriteLineAsync($"[{ToLabel(check.Status)}] {check.Name}: {check.Message}")
                .ConfigureAwait(false);
        }

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync("Serial ports:").ConfigureAwait(false);
        await WriteItemsAsync(writer, report.SerialPorts).ConfigureAwait(false);

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync("Audio devices:").ConfigureAwait(false);
        IEnumerable<string> audioLines = report.AudioDevices.Select(static device =>
            $"{device.Flow}: {device.DisplayName}{(device.IsDefault ? " [default]" : string.Empty)}");
        await WriteItemsAsync(writer, audioLines).ConfigureAwait(false);

        await writer.WriteLineAsync().ConfigureAwait(false);
        await writer.WriteLineAsync("Recommendations:").ConfigureAwait(false);
        await WriteItemsAsync(writer, report.Recommendations).ConfigureAwait(false);

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        return filePath;
    }

    private static async Task WriteItemsAsync(TextWriter writer, IEnumerable<string> items)
    {
        bool hasItems = false;
        foreach (string item in items)
        {
            hasItems = true;
            await writer.WriteLineAsync($"- {item}").ConfigureAwait(false);
        }

        if (!hasItems)
        {
            await writer.WriteLineAsync("- none").ConfigureAwait(false);
        }
    }

    private static string ToLabel(DoctorCheckStatus status) => status switch
    {
        DoctorCheckStatus.Passed => "PASS",
        DoctorCheckStatus.Warning => "WARN",
        DoctorCheckStatus.Failed => "FAIL",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };
}
