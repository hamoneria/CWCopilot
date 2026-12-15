using System.ComponentModel;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Cli.Diagnostics;

public sealed class Icom7100CwPreflightRunner(TimeProvider timeProvider)
    : IIcom7100CwPreflightRunner
{
    public async Task<Icom7100CwPreflightExecution> RunAsync(
        string portName,
        int baudRate,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset startedAt = timeProvider.GetUtcNow();
        CivTrafficCollector traffic = new(timeProvider);
        Icom7100CwState? state = null;
        string? error = null;
        try
        {
            SerialCivTransportOptions options = new(portName, baudRate);
            await using SerialCivTransport transport = new(options, traffic);
            await transport.OpenAsync(cancellationToken).ConfigureAwait(false);
            Icom7100CwController controller = new(transport);
            state = await controller.ReadStateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsRecoverableException(exception))
        {
            error = $"{exception.GetType().Name}: {DiagnosticTextSanitizer.Sanitize(exception.Message)}";
        }

        DateTimeOffset completedAt = timeProvider.GetUtcNow();
        string logPath = await Icom7100CwPreflightLogWriter.WriteAsync(
                startedAt,
                completedAt,
                portName,
                baudRate,
                traffic.GetSnapshot(),
                state,
                error,
                outputDirectory,
                cancellationToken)
            .ConfigureAwait(false);
        return new Icom7100CwPreflightExecution(state is not null, logPath, state, error);
    }

    private static bool IsRecoverableException(Exception exception) =>
        exception is ArgumentException or
            EndOfStreamException or
            FormatException or
            InvalidOperationException or
            IOException or
            TimeoutException or
            UnauthorizedAccessException or
            Win32Exception;
}
