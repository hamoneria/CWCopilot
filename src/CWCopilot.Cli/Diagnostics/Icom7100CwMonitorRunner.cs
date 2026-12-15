using System.ComponentModel;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Discovery;
using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Cli.Diagnostics;

public sealed class Icom7100CwMonitorRunner(
    TimeProvider timeProvider,
    IAudioCwMonitorRunner audioRunner) : IIcom7100CwMonitorRunner
{
    public async Task<Icom7100CwMonitorExecution> RunAsync(
        string portName,
        int baudRate,
        AudioDeviceInfo device,
        TimeSpan duration,
        string outputDirectory,
        RadioFrequency frequency,
        RadioMode mode,
        Func<CwAudioDecodeResult, ValueTask>? onMessage = null,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset startedAt = timeProvider.GetUtcNow();
        CivTrafficCollector traffic = new(timeProvider);
        Icom7100ReceiveState? initialState = null;
        Icom7100ReceiveState? configuredState = null;
        AudioCwMonitorExecution? audio = null;
        bool restoreSucceeded = false;
        string? error = null;
        string? restoreError = null;
        try
        {
            SerialCivTransportOptions options = new(portName, baudRate);
            await using SerialCivTransport transport = new(options, traffic);
            await transport.OpenAsync(cancellationToken).ConfigureAwait(false);
            Icom7100ReceiveController controller = new(transport);
            initialState = await controller.ReadStateAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await controller.SetModeAsync(mode, filter: 1, cancellationToken).ConfigureAwait(false);
                await controller.SetSquelchLevelAsync(level: 0, cancellationToken).ConfigureAwait(false);
                await controller.SetFrequencyAsync(frequency, cancellationToken).ConfigureAwait(false);
                configuredState = await controller.ReadStateAsync(cancellationToken).ConfigureAwait(false);
                EnsureConfigured(configuredState, frequency, mode);
                audio = await audioRunner.RunAsync(
                        device,
                        duration,
                        outputDirectory,
                        onMessage,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (!audio.Success)
                {
                    error = $"Audio monitor failed: {audio.Error ?? "unknown error"}";
                }
            }
            finally
            {
                (restoreSucceeded, restoreError) = await RestoreAsync(controller, initialState)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            error = $"{exception.GetType().Name}: {DiagnosticTextSanitizer.Sanitize(exception.Message)}";
        }

        if (!restoreSucceeded && initialState is not null && error is null)
        {
            error = "The original IC-7100 receive state could not be verified after restore.";
        }

        DateTimeOffset completedAt = timeProvider.GetUtcNow();
        string logPath = await Icom7100CwMonitorLogWriter.WriteAsync(
                startedAt,
                completedAt,
                portName,
                baudRate,
                device,
                duration,
                traffic.GetSnapshot(),
                initialState,
                configuredState,
                audio,
                restoreSucceeded,
                error,
                restoreError,
                outputDirectory)
            .ConfigureAwait(false);
        bool success = configuredState is not null &&
            audio?.Success == true &&
            restoreSucceeded &&
            error is null;
        return new Icom7100CwMonitorExecution(
            success,
            logPath,
            audio,
            initialState,
            configuredState,
            restoreSucceeded,
            error,
            restoreError);
    }

    private static void EnsureConfigured(
        Icom7100ReceiveState state,
        RadioFrequency frequency,
        RadioMode mode)
    {
        if (state.Frequency != frequency || state.Mode.Mode != mode || state.SquelchLevel != 0)
        {
            throw new InvalidOperationException(
                "IC-7100 read-back does not match the requested monitor configuration.");
        }
    }

    private static async Task<(bool Success, string? Error)> RestoreAsync(
        Icom7100ReceiveController controller,
        Icom7100ReceiveState initialState)
    {
        try
        {
            await controller.SetFrequencyAsync(initialState.Frequency, CancellationToken.None)
                .ConfigureAwait(false);
            await controller.SetModeAsync(
                    initialState.Mode.ModeCode,
                    initialState.Mode.Filter,
                    CancellationToken.None)
                .ConfigureAwait(false);
            await controller.SetSquelchLevelAsync(initialState.SquelchLevel, CancellationToken.None)
                .ConfigureAwait(false);
            Icom7100ReceiveState restored = await controller.ReadStateAsync(CancellationToken.None)
                .ConfigureAwait(false);
            bool success = restored.Frequency == initialState.Frequency &&
                restored.Mode.ModeCode == initialState.Mode.ModeCode &&
                restored.Mode.Filter == initialState.Mode.Filter &&
                restored.SquelchLevel == initialState.SquelchLevel;
            return success
                ? (true, null)
                : (false, "IC-7100 state verification after restore did not match.");
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            return (false, $"{exception.GetType().Name}: " +
                DiagnosticTextSanitizer.Sanitize(exception.Message));
        }
    }

    private static bool IsRecoverable(Exception exception) =>
        exception is ArgumentException or
            EndOfStreamException or
            FormatException or
            InvalidOperationException or
            IOException or
            OperationCanceledException or
            TimeoutException or
            UnauthorizedAccessException or
            Win32Exception;
}
