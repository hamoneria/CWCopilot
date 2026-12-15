using System.ComponentModel;
using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Cli.Diagnostics;

public sealed class Icom7100CwTransmitTestRunner(
    TimeProvider timeProvider,
    Icom7100CwTransmitScenario scenario = Icom7100CwTransmitScenario.ControlledTest)
    : IIcom7100CwTransmitTestRunner
{
    public async Task<Icom7100CwTransmitTestExecution> RunAsync(
        string portName,
        int baudRate,
        RadioFrequency frequency,
        string message,
        int wordsPerMinute,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset startedAt = timeProvider.GetUtcNow();
        CivTrafficCollector traffic = new(timeProvider);
        Icom7100CwState? initial = null;
        Icom7100CwState? configured = null;
        Icom7100CwState? restored = null;
        bool restoreSucceeded = false;
        bool wasCancelled = false;
        string? error = null;
        try
        {
            MorseKeyingPlan plan = MorseKeyingEncoder.Encode(message, wordsPerMinute);
            SerialCivTransportOptions transportOptions = new(portName, baudRate);
            SerialCivTransport transport = new(transportOptions, traffic);
            await using Icom7100CwKeyer keyer = new(transport, timeProvider);
            try
            {
                await keyer.SendTestAsync(
                        plan,
                        new Icom7100CwTestOptions(frequency),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                initial = keyer.LastInitialState;
                configured = keyer.LastConfiguredState;
                restored = keyer.LastRestoredState;
                restoreSucceeded = keyer.LastRestoreSucceeded;
            }
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            error = "CW transmit test was cancelled; stop and restoration were requested.";
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            error = $"{exception.GetType().Name}: {DiagnosticTextSanitizer.Sanitize(exception.Message)}";
        }

        DateTimeOffset completedAt = timeProvider.GetUtcNow();
        string logPath = await Icom7100CwTransmitTestLogWriter.WriteAsync(
                scenario,
                startedAt,
                completedAt,
                portName,
                baudRate,
                frequency,
                message,
                wordsPerMinute,
                Icom7100CwTestOptions.DefaultLowRfPowerLevel,
                traffic.GetSnapshot(),
                initial,
                configured,
                restored,
                restoreSucceeded,
                wasCancelled,
                error,
                outputDirectory,
                CancellationToken.None)
            .ConfigureAwait(false);
        bool success = error is null && restoreSucceeded;
        return new Icom7100CwTransmitTestExecution(
            success,
            logPath,
            initial,
            configured,
            restored,
            restoreSucceeded,
            wasCancelled,
            error);
    }

    private static bool IsRecoverable(Exception exception) =>
        exception is ArgumentException or
            EndOfStreamException or
            FormatException or
            InvalidOperationException or
            IOException or
            TimeoutException or
            UnauthorizedAccessException or
            Win32Exception;
}
