using System.ComponentModel;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;
using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Cli.Diagnostics;

public sealed class Icom7100ReceiveAudioProbeRunner(
    TimeProvider timeProvider,
    IAudioInputProbeRunner audioProbeRunner) : IIcom7100ReceiveAudioProbeRunner
{
    private static readonly TimeSpan SamplerWarmupDuration = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan TuningSettleDuration = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ScanPointDuration = TimeSpan.FromSeconds(1);
    private static readonly CwToneAnalysisOptions ScanAnalysisOptions = new()
    {
        MinimumFrameSnrDb = 12,
        MinimumOverallSnrDb = 12,
        MinimumStableFrameFraction = 0.25
    };

    public async Task<Icom7100ReceiveAudioProbeExecution> RunAsync(
        string portName,
        int baudRate,
        AudioDeviceInfo device,
        TimeSpan duration,
        string outputDirectory,
        RadioFrequency? requestedFrequency = null,
        RadioMode? requestedMode = null,
        CancellationToken cancellationToken = default)
    {
        if ((requestedFrequency is null) != (requestedMode is null))
        {
            throw new ArgumentException(
                "Explicit receive frequency and mode must be provided together.");
        }

        DateTimeOffset startedAt = timeProvider.GetUtcNow();
        CivTrafficCollector traffic = new(timeProvider);
        Icom7100ReceiveState? initialState = null;
        Icom7100ReceiveState? configuredState = null;
        AudioInputProbeExecution? audio = null;
        List<Icom7100CwScanPoint> scanPoints = [];
        string? scanWaveFilePath = null;
        string? error = null;
        string? restoreError = null;
        bool restoreSucceeded = false;

        try
        {
            SerialCivTransportOptions options = new(portName, baudRate);
            await using SerialCivTransport transport = new(options, traffic);
            await transport.OpenAsync(cancellationToken).ConfigureAwait(false);
            Icom7100ReceiveController controller = new(transport);

            initialState = await controller.ReadStateAsync(cancellationToken).ConfigureAwait(false);
            RadioFrequency centerFrequency = requestedFrequency ??
                CwReceiveFrequencySelector.SelectForCurrentBand(initialState.Frequency);
            RadioMode receiveMode = requestedMode ?? RadioMode.Cw;
            IReadOnlyList<RadioFrequency> scanFrequencies = requestedFrequency is null
                ? CwReceiveFrequencySelector.CreateDiagnosticScan(initialState.Frequency)
                : [requestedFrequency.Value];

            try
            {
                byte scanFilter = receiveMode == RadioMode.Cw ? (byte)3 : (byte)1;
                await controller.SetModeAsync(receiveMode, scanFilter, cancellationToken)
                    .ConfigureAwait(false);
                await controller.SetSquelchLevelAsync(level: 0, cancellationToken)
                    .ConfigureAwait(false);

                await using (WasapiInputSampler sampler = new(device.Id))
                {
                    List<float> scanSamples = [];
                    int scanSampleRate = 0;
                    int scanChannels = 0;
                    await sampler.StartAsync(SamplerWarmupDuration, cancellationToken)
                        .ConfigureAwait(false);
                    foreach (RadioFrequency scanFrequency in scanFrequencies)
                    {
                        await controller.SetFrequencyAsync(scanFrequency, cancellationToken)
                            .ConfigureAwait(false);
                        await Task.Delay(TuningSettleDuration, cancellationToken).ConfigureAwait(false);
                        WasapiSampleBlock sampleBlock = await sampler.CaptureAsync(
                                ScanPointDuration,
                                cancellationToken)
                            .ConfigureAwait(false);
                        CwToneAnalysisResult analysis = CwToneAnalyzer.Analyze(
                            sampleBlock.Samples,
                            sampleBlock.SampleRate,
                            sampleBlock.Channels,
                            ScanAnalysisOptions);
                        scanPoints.Add(new Icom7100CwScanPoint(scanFrequency, analysis));
                        scanSampleRate = sampleBlock.SampleRate;
                        scanChannels = sampleBlock.Channels;
                        scanSamples.AddRange(sampleBlock.Samples);
                    }

                    scanWaveFilePath = Path.Combine(
                        outputDirectory,
                        $"cwcopilot-cw-scan-{startedAt:yyyyMMddTHHmmssZ}.wav");
                    FloatWaveFileWriter.Write(
                        scanWaveFilePath,
                        scanSampleRate,
                        scanChannels,
                        scanSamples.ToArray());
                }

                RadioFrequency targetFrequency = requestedFrequency ??
                    SelectBestFrequency(scanPoints, centerFrequency);
                await controller.SetFrequencyAsync(targetFrequency, cancellationToken)
                    .ConfigureAwait(false);
                await controller.SetModeAsync(receiveMode, filter: 1, cancellationToken)
                    .ConfigureAwait(false);
                configuredState = await controller.ReadStateAsync(cancellationToken).ConfigureAwait(false);
                EnsureReceiveConfiguration(configuredState, targetFrequency, receiveMode);

                audio = await audioProbeRunner.RunAsync(
                        device,
                        duration,
                        outputDirectory,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (!audio.Success)
                {
                    error = $"Audio capture failed: {audio.Error ?? "unknown error"}";
                }
            }
            finally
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
                    await controller.SetSquelchLevelAsync(
                            initialState.SquelchLevel,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                    Icom7100ReceiveState restored = await controller.ReadStateAsync(CancellationToken.None)
                        .ConfigureAwait(false);
                    restoreSucceeded = restored.Frequency == initialState.Frequency &&
                        restored.Mode.ModeCode == initialState.Mode.ModeCode &&
                        restored.Mode.Filter == initialState.Mode.Filter &&
                        restored.SquelchLevel == initialState.SquelchLevel;
                    if (!restoreSucceeded)
                    {
                        restoreError = "IC-7100 state verification after restore did not match.";
                    }
                }
                catch (Exception exception) when (IsRecoverableProbeException(exception))
                {
                    restoreError = $"{exception.GetType().Name}: " +
                        DiagnosticTextSanitizer.Sanitize(exception.Message);
                }
            }
        }
        catch (Exception exception) when (IsRecoverableProbeException(exception))
        {
            error = $"{exception.GetType().Name}: {DiagnosticTextSanitizer.Sanitize(exception.Message)}";
        }

        if (!restoreSucceeded && initialState is not null && error is null)
        {
            error = "The original IC-7100 receive state could not be verified after restore.";
        }

        DateTimeOffset completedAt = timeProvider.GetUtcNow();
        string catLogPath = await Icom7100ReceiveAudioProbeLogWriter.WriteAsync(
                startedAt,
                completedAt,
                portName,
                baudRate,
                device,
                duration,
                traffic.GetSnapshot(),
                initialState,
                configuredState,
                scanPoints,
                scanWaveFilePath,
                audio,
                restoreSucceeded,
                error,
                restoreError,
                outputDirectory,
                cancellationToken)
            .ConfigureAwait(false);

        bool success = configuredState is not null &&
            audio?.Success == true &&
            restoreSucceeded &&
            error is null;
        return new Icom7100ReceiveAudioProbeExecution(
            success,
            catLogPath,
            audio,
            initialState,
            configuredState,
            scanPoints,
            scanWaveFilePath,
            restoreSucceeded,
            error,
            restoreError);
    }

    private static void EnsureReceiveConfiguration(
        Icom7100ReceiveState state,
        RadioFrequency expectedFrequency,
        RadioMode expectedMode)
    {
        if (state.Frequency != expectedFrequency ||
            state.Mode.Mode != expectedMode ||
            state.SquelchLevel != 0)
        {
            throw new InvalidOperationException(
                "IC-7100 read-back does not match the requested CW receive configuration.");
        }
    }

    private static RadioFrequency SelectBestFrequency(
        IReadOnlyList<Icom7100CwScanPoint> scanPoints,
        RadioFrequency fallback)
    {
        Icom7100CwScanPoint? best = scanPoints
            .Where(static point => point.Analysis.HasStableTone)
            .OrderByDescending(static point => point.Analysis.StableToneFrameFraction)
            .ThenByDescending(static point => point.Analysis.DominantToneSnrDb)
            .FirstOrDefault();
        return best?.Frequency ?? fallback;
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
