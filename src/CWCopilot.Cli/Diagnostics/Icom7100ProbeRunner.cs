using System.ComponentModel;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Cli.Diagnostics;

public sealed class Icom7100ProbeRunner(TimeProvider timeProvider) : IIcom7100ProbeRunner
{
    public async Task<Icom7100ProbeExecution> RunAsync(
        string portName,
        int baudRate,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset startedAt = timeProvider.GetUtcNow();
        CivTrafficCollector traffic = new(timeProvider);
        Icom7100ProbeResult? result = null;
        string? error = null;

        try
        {
            SerialCivTransportOptions options = new(portName, baudRate);
            await using SerialCivTransport transport = new(options, traffic);
            Icom7100ReadOnlyProbe probe = new(transport);
            result = await probe.RunAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsRecoverableProbeException(exception))
        {
            error = $"{exception.GetType().Name}: {DiagnosticTextSanitizer.Sanitize(exception.Message)}";
        }

        DateTimeOffset completedAt = timeProvider.GetUtcNow();
        string logPath = await Icom7100ProbeLogWriter.WriteAsync(
                startedAt,
                completedAt,
                portName,
                baudRate,
                traffic.GetSnapshot(),
                result,
                error,
                outputDirectory,
                cancellationToken)
            .ConfigureAwait(false);

        return new Icom7100ProbeExecution(result is not null, logPath, result, error);
    }

    private static bool IsRecoverableProbeException(Exception exception) =>
        exception is ArgumentException or
            EndOfStreamException or
            FormatException or
            InvalidOperationException or
            IOException or
            TimeoutException or
            UnauthorizedAccessException or
            Win32Exception;
}
