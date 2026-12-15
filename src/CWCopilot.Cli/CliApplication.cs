using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Discovery;
using CWCopilot.Cli.Diagnostics;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Radio.Discovery;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;
using CWCopilot.Radio.Simulation;
using CWCopilot.Runtime.Diagnostics;
using CWCopilot.Runtime.Settings;
using CWCopilot.Storage.Adif;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Cli;

public static class CliApplication
{
    public static Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        CancellationToken cancellationToken = default) =>
        RunAsync(
            args,
            output,
            new SerialPortDiscovery(),
            new WasapiAudioDeviceDiscovery(),
            probeRunner: null,
            audioProbeRunner: null,
            receiveAudioProbeRunner: null,
            audioCwMonitorRunner: null,
            icom7100CwMonitorRunner: null,
            icom7100CwPreflightRunner: null,
            icom7100CwTransmitTestRunner: null,
            cancellationToken);

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        ISerialPortDiscovery serialPortDiscovery,
        IAudioDeviceDiscovery audioDeviceDiscovery,
        IIcom7100ProbeRunner? probeRunner = null,
        IAudioInputProbeRunner? audioProbeRunner = null,
        IIcom7100ReceiveAudioProbeRunner? receiveAudioProbeRunner = null,
        IAudioCwMonitorRunner? audioCwMonitorRunner = null,
        IIcom7100CwMonitorRunner? icom7100CwMonitorRunner = null,
        IIcom7100CwPreflightRunner? icom7100CwPreflightRunner = null,
        IIcom7100CwTransmitTestRunner? icom7100CwTransmitTestRunner = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(serialPortDiscovery);
        ArgumentNullException.ThrowIfNull(audioDeviceDiscovery);

        CliLanguageSelection language;
        try
        {
            language = CliLanguageSelection.Resolve(args);
        }
        catch (ArgumentException exception)
        {
            await output.WriteLineAsync($"Error: {exception.Message}").ConfigureAwait(false);
            return 2;
        }
        using IDisposable languageScope = CliText.Push(language.Language);
        args = language.Arguments;

        if (args.Count == 0 || IsHelp(args))
        {
            await WriteHelpAsync(output).ConfigureAwait(false);
            return 0;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (args[0].Equals("agent", StringComparison.OrdinalIgnoreCase))
        {
            return await AgentCliCommand.RunAsync(args, output, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("robot", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("qso-dry-run", StringComparison.OrdinalIgnoreCase))
        {
            return await QsoRobotCliCommand.RunAsync(args, output, cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("ai", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("dry-run", StringComparison.OrdinalIgnoreCase))
        {
            return await AiDryRunCliCommand.RunAsync(args, output, cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("ai", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("provider-test", StringComparison.OrdinalIgnoreCase))
        {
            string settingsPath = Path.Combine(
                Environment.CurrentDirectory,
                "local",
                "settings",
                "ai.json");
            return await AiProviderTestCliCommand.RunAsync(
                    args,
                    output,
                    new AiProviderSettingsStore(settingsPath),
                    new WindowsCredentialManagerAiStore(),
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("settings", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("ic7100", StringComparison.OrdinalIgnoreCase))
        {
            string settingsDirectory = Path.Combine(Environment.CurrentDirectory, "local", "settings");
            Icom7100SettingsCommand command = new(
                new Icom7100SettingsStore(Path.Combine(settingsDirectory, "ic7100.json")),
                audioDeviceDiscovery,
                Path.Combine(Environment.CurrentDirectory, "local", "diagnostics"));
            return await command.RunAsync(args, output, cancellationToken).ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("settings", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("ai", StringComparison.OrdinalIgnoreCase))
        {
            AiProviderSettingsStore store = new(
                Path.Combine(Environment.CurrentDirectory, "local", "settings", "ai.json"));
            return await AiSettingsCliCommand.RunAsync(args, output, store, cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("profile", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("show", StringComparison.OrdinalIgnoreCase))
        {
            return await RunProfileShowAsync(args, output, cancellationToken).ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("profile", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("set", StringComparison.OrdinalIgnoreCase))
        {
            return await RunProfileSetAsync(args, output, cancellationToken).ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("log", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("add", StringComparison.OrdinalIgnoreCase))
        {
            return await RunLogAddAsync(args, output, cancellationToken).ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("cw", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("encode", StringComparison.OrdinalIgnoreCase))
        {
            return await RunCwEncodeAsync(args, output).ConfigureAwait(false);
        }

        if (Matches(args, "bands", "cw"))
        {
            return await RunCwBandsAsync(output).ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("audio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("replay", StringComparison.OrdinalIgnoreCase))
        {
            return await RunAudioReplayAsync(args, output).ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("audio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("monitor", StringComparison.OrdinalIgnoreCase))
        {
            return await RunAudioCwMonitorAsync(
                    args,
                    output,
                    audioDeviceDiscovery,
                    audioCwMonitorRunner ?? new AudioCwMonitorRunner(TimeProvider.System),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("audio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("decode", StringComparison.OrdinalIgnoreCase))
        {
            return await RunAudioDecodeAsync(args, output).ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("audio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("analyze", StringComparison.OrdinalIgnoreCase))
        {
            return await RunAudioAnalysisAsync(args, output).ConfigureAwait(false);
        }

        if (args.Count >= 2 &&
            args[0].Equals("audio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("probe", StringComparison.OrdinalIgnoreCase))
        {
            return await RunAudioInputProbeAsync(
                    args,
                    output,
                    audioDeviceDiscovery,
                    audioProbeRunner ?? new AudioInputProbeRunner(TimeProvider.System),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 3 &&
            args[0].Equals("radio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("send-cw", StringComparison.OrdinalIgnoreCase) &&
            args[2].Equals("ic7100", StringComparison.OrdinalIgnoreCase))
        {
            return await RunIcom7100ManualCwTransmitAsync(
                    args,
                    output,
                    icom7100CwTransmitTestRunner ??
                        new Icom7100CwTransmitTestRunner(
                            TimeProvider.System,
                            Icom7100CwTransmitScenario.Manual),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 3 &&
            args[0].Equals("radio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("transmit-test", StringComparison.OrdinalIgnoreCase) &&
            args[2].Equals("ic7100", StringComparison.OrdinalIgnoreCase))
        {
            return await RunIcom7100CwTransmitTestAsync(
                    args,
                    output,
                    icom7100CwTransmitTestRunner ??
                        new Icom7100CwTransmitTestRunner(TimeProvider.System),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 3 &&
            args[0].Equals("radio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("cw-preflight", StringComparison.OrdinalIgnoreCase) &&
            args[2].Equals("ic7100", StringComparison.OrdinalIgnoreCase))
        {
            return await RunIcom7100CwPreflightAsync(
                    args,
                    output,
                    icom7100CwPreflightRunner ?? new Icom7100CwPreflightRunner(TimeProvider.System),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 3 &&
            args[0].Equals("radio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("monitor", StringComparison.OrdinalIgnoreCase) &&
            args[2].Equals("ic7100", StringComparison.OrdinalIgnoreCase))
        {
            IAudioCwMonitorRunner audioMonitor =
                audioCwMonitorRunner ?? new AudioCwMonitorRunner(TimeProvider.System);
            return await RunIcom7100CwMonitorAsync(
                    args,
                    output,
                    audioDeviceDiscovery,
                    icom7100CwMonitorRunner ?? new Icom7100CwMonitorRunner(
                        TimeProvider.System,
                        audioMonitor),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 3 &&
            args[0].Equals("radio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("receive-audio-probe", StringComparison.OrdinalIgnoreCase) &&
            args[2].Equals("ic7100", StringComparison.OrdinalIgnoreCase))
        {
            return await RunIcom7100ReceiveAudioProbeAsync(
                    args,
                    output,
                    audioDeviceDiscovery,
                    receiveAudioProbeRunner ?? new Icom7100ReceiveAudioProbeRunner(
                        TimeProvider.System,
                        audioProbeRunner ?? new AudioInputProbeRunner(TimeProvider.System)),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (args.Count >= 3 &&
            args[0].Equals("radio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("probe", StringComparison.OrdinalIgnoreCase) &&
            args[2].Equals("ic7100", StringComparison.OrdinalIgnoreCase))
        {
            return await RunIcom7100ProbeAsync(
                    args,
                    output,
                    probeRunner ?? new Icom7100ProbeRunner(TimeProvider.System),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (args[0].Equals("doctor", StringComparison.OrdinalIgnoreCase))
        {
            return await RunDoctorAsync(
                    args,
                    output,
                    serialPortDiscovery,
                    audioDeviceDiscovery,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (Matches(args, "devices", "serial"))
        {
            await WriteSerialDevicesAsync(serialPortDiscovery, output).ConfigureAwait(false);
            return 0;
        }

        if (Matches(args, "devices", "audio"))
        {
            await WriteAudioDevicesAsync(audioDeviceDiscovery, output).ConfigureAwait(false);
            return 0;
        }

        await using SimulatedRadio radio = new();
        await radio.ConnectAsync(cancellationToken).ConfigureAwait(false);

        if (Matches(args, "radio", "status"))
        {
            await WriteStateAsync(radio, output, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        if (args.Count == 3 &&
            args[0].Equals("radio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("set-frequency", StringComparison.OrdinalIgnoreCase))
        {
            if (!long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out long hertz))
            {
                await output.WriteLineAsync("Error: frequency must be an integer number of Hz.")
                    .ConfigureAwait(false);
                return 2;
            }

            try
            {
                await radio.SetFrequencyAsync(new RadioFrequency(hertz), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ArgumentOutOfRangeException)
            {
                await output.WriteLineAsync("Error: frequency is outside the allowed range.")
                    .ConfigureAwait(false);
                return 2;
            }

            await WriteStateAsync(radio, output, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        if (args.Count == 3 &&
            args[0].Equals("radio", StringComparison.OrdinalIgnoreCase) &&
            args[1].Equals("set-mode", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse(args[2], ignoreCase: true, out RadioMode mode))
            {
                await output.WriteLineAsync("Error: unknown radio mode.").ConfigureAwait(false);
                return 2;
            }

            await radio.SetModeAsync(mode, cancellationToken).ConfigureAwait(false);
            await WriteStateAsync(radio, output, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        await output.WriteLineAsync(CliText.Get("unknown_command"))
            .ConfigureAwait(false);
        return 2;
    }

    private static async Task<int> RunAudioInputProbeAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        IAudioDeviceDiscovery audioDeviceDiscovery,
        IAudioInputProbeRunner probeRunner,
        CancellationToken cancellationToken)
    {
        const double defaultSeconds = 10;
        int? inputIndex = null;
        double seconds = defaultSeconds;
        string outputDirectory = Path.Combine(Environment.CurrentDirectory, "local", "diagnostics");

        for (int index = 2; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                await WriteAudioProbeUsageErrorAsync(output).ConfigureAwait(false);
                return 2;
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--input", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedIndex) ||
                    parsedIndex <= 0)
                {
                    await output.WriteLineAsync("Error: input must be a positive device number.")
                        .ConfigureAwait(false);
                    return 2;
                }

                inputIndex = parsedIndex;
            }
            else if (option.Equals("--seconds", StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out seconds) ||
                    seconds is < 1 or > 600)
                {
                    await output.WriteLineAsync("Error: duration must be between 1 and 600 seconds.")
                        .ConfigureAwait(false);
                    return 2;
                }
            }
            else if (option.Equals("--output", StringComparison.OrdinalIgnoreCase))
            {
                outputDirectory = value;
            }
            else
            {
                await WriteAudioProbeUsageErrorAsync(output).ConfigureAwait(false);
                return 2;
            }
        }

        if (inputIndex is null)
        {
            await output.WriteLineAsync("Error: specify an input explicitly, for example --input 1.")
                .ConfigureAwait(false);
            return 2;
        }

        AudioDeviceInfo[] inputDevices;
        try
        {
            inputDevices = audioDeviceDiscovery.DiscoverActiveDevices()
                .Where(static device => device.Flow == AudioDeviceFlow.Input)
                .ToArray();
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            await output.WriteLineAsync(
                    $"WASAPI error: {DiagnosticTextSanitizer.Sanitize(exception.Message)}")
                .ConfigureAwait(false);
            return 3;
        }

        if (inputIndex > inputDevices.Length)
        {
            await output.WriteLineAsync(
                    $"Error: input #{inputIndex} was not found. Run devices audio first.")
                .ConfigureAwait(false);
            return 2;
        }

        AudioDeviceInfo selectedDevice = inputDevices[inputIndex.Value - 1];
        await output.WriteLineAsync($"Recording from input #{inputIndex}: {selectedDevice.DisplayName}")
            .ConfigureAwait(false);
        await output.WriteLineAsync("PTT/TX is unavailable; only audio receive is active.")
            .ConfigureAwait(false);

        AudioInputProbeExecution execution = await probeRunner.RunAsync(
                selectedDevice,
                TimeSpan.FromSeconds(seconds),
                outputDirectory,
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"Private audio log: {execution.LogPath}").ConfigureAwait(false);
        if (execution.WaveFilePath is not null)
        {
            await output.WriteLineAsync($"Private WAV: {execution.WaveFilePath}").ConfigureAwait(false);
        }

        if (execution.Success && execution.Result is not null)
        {
            await output.WriteLineAsync(
                    $"Audio: {execution.Result.SampleRate} Hz, {execution.Result.Channels} ch, " +
                    $"peak {execution.Result.Signal.PeakDbfs:0.00} dBFS, " +
                    $"RMS {execution.Result.Signal.RmsDbfs:0.00} dBFS")
                .ConfigureAwait(false);
            if (execution.ToneAnalysis is not null)
            {
                await output.WriteLineAsync(
                        execution.ToneAnalysis.HasStableTone
                            ? $"CW tone: {execution.ToneAnalysis.DominantFrequency:0} Hz, " +
                              $"stable frames {execution.ToneAnalysis.StableToneFrameFraction:P1}"
                            : "No stable CW tone was detected.")
                    .ConfigureAwait(false);
            }

            if (execution.DecodeResult?.HasCwSignal == true)
            {
                await output.WriteLineAsync(
                        $"CW decode ({execution.DecodeResult.WordsPerMinute:0.0} WPM): " +
                        execution.DecodeResult.Text)
                    .ConfigureAwait(false);
            }

            return 0;
        }

        await output.WriteLineAsync($"Audio probe failed: {execution.Error ?? "unknown error"}")
            .ConfigureAwait(false);
        return 5;
    }

    private static async Task<int> RunProfileShowAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        if (args.Count != 2)
        {
            await output.WriteLineAsync("Error: profile show.").ConfigureAwait(false);
            return 2;
        }

        try
        {
            OperatorProfile? profile = await CreateOperatorProfileStore()
                .LoadAsync(cancellationToken)
                .ConfigureAwait(false);
            if (profile is null)
            {
                await output.WriteLineAsync("The local operator profile is not configured.")
                    .ConfigureAwait(false);
                return 0;
            }

            await output.WriteLineAsync($"Callsign: {profile.Callsign}").ConfigureAwait(false);
            await output.WriteLineAsync($"Name: {profile.Name ?? "-"}").ConfigureAwait(false);
            await output.WriteLineAsync($"QTH: {profile.Qth ?? "-"}").ConfigureAwait(false);
            await output.WriteLineAsync($"Locator: {profile.Locator ?? "-"}").ConfigureAwait(false);
            await output.WriteLineAsync($"Country: {profile.Country ?? "-"}").ConfigureAwait(false);
            await output.WriteLineAsync($"City: {profile.City ?? "-"}").ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or
                                           InvalidDataException or
                                           IOException or
                                           JsonException or
                                           UnauthorizedAccessException)
        {
            await output.WriteLineAsync(
                    $"Could not read the local profile: " +
                    DiagnosticTextSanitizer.Sanitize(exception.Message))
                .ConfigureAwait(false);
            return 5;
        }
    }

    private static async Task<int> RunProfileSetAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        string? callsign = null;
        string? name = null;
        string? qth = null;
        string? locator = null;
        string? country = null;
        string? city = null;
        for (int index = 2; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                return await WriteProfileSetUsageErrorAsync(output).ConfigureAwait(false);
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--callsign", StringComparison.OrdinalIgnoreCase))
            {
                callsign = value;
            }
            else if (option.Equals("--name", StringComparison.OrdinalIgnoreCase))
            {
                name = value;
            }
            else if (option.Equals("--qth", StringComparison.OrdinalIgnoreCase))
            {
                qth = value;
            }
            else if (option.Equals("--locator", StringComparison.OrdinalIgnoreCase))
            {
                locator = value;
            }
            else if (option.Equals("--country", StringComparison.OrdinalIgnoreCase))
            {
                country = value;
            }
            else if (option.Equals("--city", StringComparison.OrdinalIgnoreCase))
            {
                city = value;
            }
            else
            {
                return await WriteProfileSetUsageErrorAsync(output).ConfigureAwait(false);
            }
        }

        if (string.IsNullOrWhiteSpace(callsign))
        {
            return await WriteProfileSetUsageErrorAsync(output).ConfigureAwait(false);
        }

        try
        {
            OperatorProfile profile = new(callsign, name, qth, locator, country, city);
            await CreateOperatorProfileStore().SaveAsync(profile, cancellationToken)
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    "The profile was saved in private local/settings and excluded from Git.")
                .ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or
                                           IOException or
                                           UnauthorizedAccessException)
        {
            await output.WriteLineAsync(
                    $"Could not save the local profile: " +
                    DiagnosticTextSanitizer.Sanitize(exception.Message))
                .ConfigureAwait(false);
            return 5;
        }
    }

    private static OperatorProfileStore CreateOperatorProfileStore() =>
        new(Path.Combine(
            Environment.CurrentDirectory,
            "local",
            "settings",
            "operator.json"));

    private static async Task<int> RunLogAddAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        string? callsign = null;
        long? frequencyHertz = null;
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        string? rstSent = null;
        string? rstReceived = null;
        for (int index = 2; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                return await WriteLogAddUsageErrorAsync(output).ConfigureAwait(false);
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--call", StringComparison.OrdinalIgnoreCase))
            {
                callsign = value;
            }
            else if (option.Equals("--frequency-hz", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(
                        value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out long parsedFrequency))
                {
                    return await WriteLogAddUsageErrorAsync(output).ConfigureAwait(false);
                }

                frequencyHertz = parsedFrequency;
            }
            else if (option.Equals("--time-utc", StringComparison.OrdinalIgnoreCase))
            {
                if (!DateTimeOffset.TryParse(
                        value,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out startedAt))
                {
                    return await WriteLogAddUsageErrorAsync(output).ConfigureAwait(false);
                }
            }
            else if (option.Equals("--rst-sent", StringComparison.OrdinalIgnoreCase))
            {
                rstSent = value;
            }
            else if (option.Equals("--rst-received", StringComparison.OrdinalIgnoreCase))
            {
                rstReceived = value;
            }
            else
            {
                return await WriteLogAddUsageErrorAsync(output).ConfigureAwait(false);
            }
        }

        if (string.IsNullOrWhiteSpace(callsign) || frequencyHertz is null)
        {
            return await WriteLogAddUsageErrorAsync(output).ConfigureAwait(false);
        }

        try
        {
            OperatorProfile? profile = await CreateOperatorProfileStore()
                .LoadAsync(cancellationToken)
                .ConfigureAwait(false);
            if (profile is null)
            {
                await output.WriteLineAsync(
                        "Error: configure the local profile with profile set first.")
                    .ConfigureAwait(false);
                return 2;
            }

            QsoLogEntry entry = new(
                startedAt,
                callsign,
                new RadioFrequency(frequencyHertz.Value),
                rstSent,
                rstReceived);
            using AdifLogStore store = new(
                Path.Combine(
                    Environment.CurrentDirectory,
                    "local",
                    "logbook",
                    "cwcopilot.adi"),
                TimeProvider.System);
            await store.AppendAsync(entry, profile.Callsign, cancellationToken)
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    "QSO added to private local/logbook/cwcopilot.adi.")
                .ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or
                                           InvalidDataException or
                                           IOException or
                                           JsonException or
                                           UnauthorizedAccessException)
        {
            await output.WriteLineAsync(
                    $"Could not write the local ADIF logbook: " +
                    DiagnosticTextSanitizer.Sanitize(exception.Message))
                .ConfigureAwait(false);
            return 5;
        }
    }

    private static async Task<int> WriteLogAddUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: log add --call <call> --frequency-hz <Hz> " +
                "[--time-utc <ISO-8601>] [--rst-sent <RST>] [--rst-received <RST>].")
            .ConfigureAwait(false);
        return 2;
    }

    private static async Task<int> RunCwEncodeAsync(
        IReadOnlyList<string> args,
        TextWriter output)
    {
        const int defaultWordsPerMinute = 20;
        string? text = null;
        int wordsPerMinute = defaultWordsPerMinute;
        for (int index = 2; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                return await WriteCwEncodeUsageErrorAsync(output).ConfigureAwait(false);
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--text", StringComparison.OrdinalIgnoreCase))
            {
                text = value;
            }
            else if (option.Equals("--wpm", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(
                        value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out wordsPerMinute))
                {
                    return await WriteCwEncodeUsageErrorAsync(output).ConfigureAwait(false);
                }
            }
            else
            {
                return await WriteCwEncodeUsageErrorAsync(output).ConfigureAwait(false);
            }
        }

        try
        {
            MorseKeyingPlan plan = MorseKeyingEncoder.Encode(text ?? string.Empty, wordsPerMinute);
            await output.WriteLineAsync($"Text: {plan.Text}").ConfigureAwait(false);
            await output.WriteLineAsync($"Morse: {MorseAlphabet.EncodeText(plan.Text)}")
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"Timing: {plan.WordsPerMinute} WPM, " +
                    $"{plan.Events.Count} events, {plan.TotalDuration.TotalSeconds:0.###} s.")
                .ConfigureAwait(false);
            await output.WriteLineAsync("Dry run: radio and PTT/TX are not used.")
                .ConfigureAwait(false);
            return 0;
        }
        catch (ArgumentException exception)
        {
            await output.WriteLineAsync($"CW encoding error: {exception.Message}")
                .ConfigureAwait(false);
            return 2;
        }
    }

    private static async Task<int> WriteCwEncodeUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync("Error: cw encode --text <text> [--wpm <5-60>].")
            .ConfigureAwait(false);
        return 2;
    }

    private static async Task<int> RunCwBandsAsync(TextWriter output)
    {
        await output.WriteLineAsync("IARU Region 1 CW recommendations:").ConfigureAwait(false);
        foreach (CwBandRecommendation band in IaruRegion1CwBandCatalog.Bands)
        {
            await output.WriteLineAsync(
                    $"  {band.Name,-6}  {band.CwStart.Megahertz:0.######}–" +
                    $"{band.CwEnd.Megahertz:0.######} MHz")
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync(
                "These are band-plan recommendations, not permission to transmit; " +
                "check your license and national regulations.")
            .ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> WriteProfileSetUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: profile set --callsign <call> [--name <name>] [--qth <qth>] " +
                "[--locator <grid>] [--country <country>] [--city <city>].")
            .ConfigureAwait(false);
        return 2;
    }

    private static Task WriteAudioProbeUsageErrorAsync(TextWriter output) =>
        output.WriteLineAsync(
            "Error: audio probe --input <number> [--seconds <1-600>] [--output <directory>].");

    private static async Task<int> RunAudioAnalysisAsync(
        IReadOnlyList<string> args,
        TextWriter output)
    {
        if (args.Count != 4 || !args[2].Equals("--wav", StringComparison.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("Error: audio analyze --wav <private-wave-file>.")
                .ConfigureAwait(false);
            return 2;
        }

        try
        {
            CwToneAnalysisResult result = WaveFileCwAnalyzer.Analyze(args[3]);
            await output.WriteLineAsync($"WAV: {Path.GetFileName(args[3])}").ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"Audio: {result.SampleRate} Hz, {result.Channels} ch, {result.Duration.TotalSeconds:0.000} s")
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"Peak {result.Signal.PeakDbfs:0.00} dBFS, RMS {result.Signal.RmsDbfs:0.00} dBFS")
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"Dominant: {result.DominantFrequency:0.0} Hz, " +
                    $"SNR {result.DominantToneSnrDb:0.00} dB, " +
                    $"stable frames {result.StableToneFrameFraction:P1}")
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    result.HasStableTone
                        ? "Result: a stable CW tone was detected."
                        : "Result: no stable CW tone was detected.")
                .ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or
                                           InvalidDataException or
                                           IOException or
                                           NotSupportedException)
        {
            await output.WriteLineAsync(
                    $"WAV analysis error: {DiagnosticTextSanitizer.Sanitize(exception.Message)}")
                .ConfigureAwait(false);
            return 5;
        }
    }

    private static async Task<int> RunAudioDecodeAsync(
        IReadOnlyList<string> args,
        TextWriter output)
    {
        if (args.Count != 4 || !args[2].Equals("--wav", StringComparison.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("Error: audio decode --wav <private-wave-file>.")
                .ConfigureAwait(false);
            return 2;
        }

        try
        {
            CwAudioDecodeResult result = WaveFileCwDecoder.Decode(args[3]);
            await output.WriteLineAsync($"WAV: {Path.GetFileName(args[3])}").ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"Tone: {result.ToneFrequency:0.0} Hz, " +
                    $"envelope contrast {result.EnvelopeContrastDb:0.00} dB")
                .ConfigureAwait(false);
            if (!result.HasCwSignal)
            {
                await output.WriteLineAsync(
                        "Result: no decodable CW signal was detected.")
                    .ConfigureAwait(false);
                return 0;
            }

            await output.WriteLineAsync($"Speed: {result.WordsPerMinute:0.0} WPM")
                .ConfigureAwait(false);
            if (result.StartOffset > TimeSpan.Zero)
            {
                await output.WriteLineAsync($"Start: {result.StartOffset:mm\\:ss\\.fff}")
                    .ConfigureAwait(false);
            }

            await output.WriteLineAsync($"Text: {result.Text}").ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or
                                           InvalidDataException or
                                           IOException or
                                           NotSupportedException)
        {
            await output.WriteLineAsync(
                    $"WAV decoding error: {DiagnosticTextSanitizer.Sanitize(exception.Message)}")
                .ConfigureAwait(false);
            return 5;
        }
    }

    private static async Task<int> RunAudioReplayAsync(
        IReadOnlyList<string> args,
        TextWriter output)
    {
        if (args.Count != 4 || !args[2].Equals("--wav", StringComparison.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("Error: audio replay --wav <private-wave-file>.")
                .ConfigureAwait(false);
            return 2;
        }

        try
        {
            IReadOnlyList<CwAudioDecodeResult> results = WaveFileCwStreamDecoder.Decode(args[3]);
            await output.WriteLineAsync($"WAV: {Path.GetFileName(args[3])}").ConfigureAwait(false);
            if (results.Count == 0)
            {
                await output.WriteLineAsync("Result: no decodable CW messages were detected.")
                    .ConfigureAwait(false);
                return 0;
            }

            foreach (CwAudioDecodeResult result in results)
            {
                await output.WriteLineAsync(
                        $"[{result.StartOffset:mm\\:ss\\.fff}] " +
                        $"{result.WordsPerMinute:0.0} WPM, {result.ToneFrequency:0} Hz: {result.Text}")
                    .ConfigureAwait(false);
            }

            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or
                                           InvalidDataException or
                                           IOException or
                                           NotSupportedException)
        {
            await output.WriteLineAsync(
                    $"Streaming WAV decoding error: " +
                    DiagnosticTextSanitizer.Sanitize(exception.Message))
                .ConfigureAwait(false);
            return 5;
        }
    }

    private static async Task<int> RunAudioCwMonitorAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        IAudioDeviceDiscovery audioDeviceDiscovery,
        IAudioCwMonitorRunner runner,
        CancellationToken cancellationToken)
    {
        const double defaultSeconds = 600;
        int? inputIndex = null;
        double seconds = defaultSeconds;
        string outputDirectory = Path.Combine(Environment.CurrentDirectory, "local", "diagnostics");
        for (int index = 2; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                return await WriteAudioMonitorUsageErrorAsync(output).ConfigureAwait(false);
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--input", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedInput) ||
                    parsedInput <= 0)
                {
                    await output.WriteLineAsync("Error: input must be a positive device number.")
                        .ConfigureAwait(false);
                    return 2;
                }

                inputIndex = parsedInput;
            }
            else if (option.Equals("--seconds", StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out seconds) ||
                    seconds is < 10 or > 86_400)
                {
                    await output.WriteLineAsync("Error: monitor duration must be between 10 and 86400 seconds.")
                        .ConfigureAwait(false);
                    return 2;
                }
            }
            else if (option.Equals("--output", StringComparison.OrdinalIgnoreCase))
            {
                outputDirectory = value;
            }
            else
            {
                return await WriteAudioMonitorUsageErrorAsync(output).ConfigureAwait(false);
            }
        }

        if (inputIndex is null)
        {
            await output.WriteLineAsync("Error: specify an audio input explicitly, for example --input 1.")
                .ConfigureAwait(false);
            return 2;
        }

        AudioDeviceInfo[] inputs;
        try
        {
            inputs = audioDeviceDiscovery.DiscoverActiveDevices()
                .Where(static device => device.Flow == AudioDeviceFlow.Input)
                .ToArray();
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            await output.WriteLineAsync(
                    $"WASAPI error: {DiagnosticTextSanitizer.Sanitize(exception.Message)}")
                .ConfigureAwait(false);
            return 3;
        }

        if (inputIndex > inputs.Length)
        {
            await output.WriteLineAsync($"Error: input #{inputIndex} was not found.")
                .ConfigureAwait(false);
            return 2;
        }

        AudioDeviceInfo selectedDevice = inputs[inputIndex.Value - 1];
        await output.WriteLineAsync(
                $"Continuous CW monitor: input #{inputIndex}, {seconds:0.###} s. Press Ctrl+C to stop.")
            .ConfigureAwait(false);
        await output.WriteLineAsync("PTT/TX/CW keying is unavailable.").ConfigureAwait(false);

        async ValueTask WriteMessageAsync(CwAudioDecodeResult message) =>
            await output.WriteLineAsync(
                    $"[{message.StartOffset:mm\\:ss\\.fff}] " +
                    $"{message.WordsPerMinute:0.0} WPM, {message.ToneFrequency:0} Hz: {message.Text}")
                .ConfigureAwait(false);

        AudioCwMonitorExecution execution = await runner.RunAsync(
                selectedDevice,
                TimeSpan.FromSeconds(seconds),
                outputDirectory,
                WriteMessageAsync,
                cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Private monitor log: {execution.LogPath}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Messages found: {execution.Messages.Count}")
            .ConfigureAwait(false);
        if (execution.WasCancelled)
        {
            await output.WriteLineAsync("The monitor was stopped by the user and released the audio device.")
                .ConfigureAwait(false);
        }
        if (execution.Success)
        {
            return 0;
        }

        await output.WriteLineAsync($"CW monitor ended with an error: {execution.Error ?? "unknown"}")
            .ConfigureAwait(false);
        return 5;
    }

    private static async Task<int> WriteAudioMonitorUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: audio monitor --input <number> [--seconds <10-86400>] [--output <directory>].")
            .ConfigureAwait(false);
        return 2;
    }

    private static async Task<int> RunIcom7100ReceiveAudioProbeAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        IAudioDeviceDiscovery audioDeviceDiscovery,
        IIcom7100ReceiveAudioProbeRunner runner,
        CancellationToken cancellationToken)
    {
        const int defaultBaudRate = 19_200;
        const double defaultSeconds = 10;
        string? portName = null;
        int? inputIndex = null;
        int baudRate = defaultBaudRate;
        double seconds = defaultSeconds;
        RadioFrequency? requestedFrequency = null;
        RadioMode? requestedMode = null;
        string outputDirectory = Path.Combine(Environment.CurrentDirectory, "local", "diagnostics");

        for (int index = 3; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                await WriteIcom7100ReceiveAudioProbeUsageErrorAsync(output).ConfigureAwait(false);
                return 2;
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--port", StringComparison.OrdinalIgnoreCase))
            {
                portName = value;
            }
            else if (option.Equals("--baud", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out baudRate) ||
                    baudRate is < 300 or > 921_600)
                {
                    await output.WriteLineAsync("Error: invalid baud rate.").ConfigureAwait(false);
                    return 2;
                }
            }
            else if (option.Equals("--input", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedInput) ||
                    parsedInput <= 0)
                {
                    await output.WriteLineAsync("Error: input must be a positive device number.")
                        .ConfigureAwait(false);
                    return 2;
                }

                inputIndex = parsedInput;
            }
            else if (option.Equals("--seconds", StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out seconds) ||
                    seconds is < 1 or > 600)
                {
                    await output.WriteLineAsync("Error: duration must be between 1 and 600 seconds.")
                        .ConfigureAwait(false);
                    return 2;
                }
            }
            else if (option.Equals("--frequency-hz", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long hertz) ||
                    hertz is < 100_000 or > 500_000_000)
                {
                    await output.WriteLineAsync("Error: frequency must be an integer from 100000 to 500000000 Hz.")
                        .ConfigureAwait(false);
                    return 2;
                }

                requestedFrequency = new RadioFrequency(hertz);
            }
            else if (option.Equals("--mode", StringComparison.OrdinalIgnoreCase))
            {
                if (!Enum.TryParse(value, ignoreCase: true, out RadioMode mode) ||
                    mode == RadioMode.Data)
                {
                    await output.WriteLineAsync("Error: mode must be CW, CWReverse, USB, LSB, AM, or FM.")
                        .ConfigureAwait(false);
                    return 2;
                }

                requestedMode = mode;
            }
            else if (option.Equals("--output", StringComparison.OrdinalIgnoreCase))
            {
                outputDirectory = value;
            }
            else
            {
                await WriteIcom7100ReceiveAudioProbeUsageErrorAsync(output).ConfigureAwait(false);
                return 2;
            }
        }

        if (!IsComPortName(portName) || inputIndex is null)
        {
            await output.WriteLineAsync("Error: specify a COM port and audio input number explicitly.")
                .ConfigureAwait(false);
            return 2;
        }

        if ((requestedFrequency is null) != (requestedMode is null))
        {
            await output.WriteLineAsync(
                    "Error: --frequency-hz and --mode must be specified together.")
                .ConfigureAwait(false);
            return 2;
        }

        AudioDeviceInfo[] inputs;
        try
        {
            inputs = audioDeviceDiscovery.DiscoverActiveDevices()
                .Where(static device => device.Flow == AudioDeviceFlow.Input)
                .ToArray();
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            await output.WriteLineAsync(
                    $"WASAPI error: {DiagnosticTextSanitizer.Sanitize(exception.Message)}")
                .ConfigureAwait(false);
            return 3;
        }

        if (inputIndex > inputs.Length)
        {
            await output.WriteLineAsync($"Error: input #{inputIndex} was not found.")
                .ConfigureAwait(false);
            return 2;
        }

        AudioDeviceInfo selectedDevice = inputs[inputIndex.Value - 1];
        await output.WriteLineAsync("Preparing IC-7100 for audio receive automatically.")
            .ConfigureAwait(false);
        if (requestedFrequency is not null && requestedMode is not null)
        {
            await output.WriteLineAsync(
                    $"The program will set {requestedFrequency}, {requestedMode}, open SQL, " +
                    "record audio, and restore all settings.")
                .ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(
                    "The program will select a CW frequency in the current band, open SQL, record audio, and restore all settings.")
                .ConfigureAwait(false);
        }
        await output.WriteLineAsync("PTT/TX/CW keying is unavailable; DTR/RTS is disabled.")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Audio input #{inputIndex}: {selectedDevice.DisplayName}")
            .ConfigureAwait(false);

        Icom7100ReceiveAudioProbeExecution execution = await runner.RunAsync(
                portName!,
                baudRate,
                selectedDevice,
                TimeSpan.FromSeconds(seconds),
                outputDirectory,
                requestedFrequency,
                requestedMode,
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"Private CAT scenario: {execution.CatLogPath}")
            .ConfigureAwait(false);
        if (execution.Audio is not null)
        {
            await output.WriteLineAsync($"Private audio log: {execution.Audio.LogPath}")
                .ConfigureAwait(false);
            if (execution.Audio.WaveFilePath is not null)
            {
                await output.WriteLineAsync($"Private WAV: {execution.Audio.WaveFilePath}")
                    .ConfigureAwait(false);
            }
        }

        if (execution.InitialState is not null)
        {
            await output.WriteLineAsync(
                    $"Initial state: {execution.InitialState.Frequency}, {execution.InitialState.Mode.Mode}, " +
                    $"SQL {execution.InitialState.SquelchLevel}")
                .ConfigureAwait(false);
        }

        if (execution.ConfiguredState is not null)
        {
            await output.WriteLineAsync(
                    $"Test state: {execution.ConfiguredState.Frequency}, {execution.ConfiguredState.Mode.Mode}, " +
                    $"SQL {execution.ConfiguredState.SquelchLevel}")
                .ConfigureAwait(false);
        }

        if (execution.ScanPoints.Count > 0)
        {
            int detectedPoints = execution.ScanPoints.Count(
                static point => point.Analysis.HasStableTone);
            await output.WriteLineAsync(
                    $"Tone scan: {execution.ScanPoints.Count} points, stable tone found in {detectedPoints}.")
                .ConfigureAwait(false);
        }

        if (execution.ScanWaveFilePath is not null)
        {
            await output.WriteLineAsync($"Private scan WAV: {execution.ScanWaveFilePath}")
                .ConfigureAwait(false);
        }

        if (execution.Audio?.DecodeResult?.HasCwSignal == true)
        {
            await output.WriteLineAsync(
                    $"SIGNAL RESULT: Morse was decoded " +
                    $"({execution.Audio.DecodeResult.WordsPerMinute:0.0} WPM): " +
                    execution.Audio.DecodeResult.Text)
                .ConfigureAwait(false);
        }
        else if (execution.Audio?.Success == true)
        {
            await output.WriteLineAsync(
                    "SIGNAL RESULT: automatic Morse decoding produced no text during observation.")
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync(
                execution.RestoreSucceeded
                    ? "The original frequency, mode, filter, and SQL were restored."
                    : "WARNING: restoration of the original state was not confirmed.")
            .ConfigureAwait(false);
        await output.WriteLineAsync("Observation completed; the program can now be closed.")
            .ConfigureAwait(false);

        if (execution.Success)
        {
            return 0;
        }

        await output.WriteLineAsync($"Scenario failed: {execution.Error ?? "unknown error"}")
            .ConfigureAwait(false);
        if (execution.RestoreError is not null)
        {
            await output.WriteLineAsync($"Restore error: {execution.RestoreError}")
                .ConfigureAwait(false);
        }

        return 6;
    }

    private static async Task<int> RunIcom7100CwMonitorAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        IAudioDeviceDiscovery audioDeviceDiscovery,
        IIcom7100CwMonitorRunner runner,
        CancellationToken cancellationToken)
    {
        const int defaultBaudRate = 19_200;
        const double defaultSeconds = 600;
        string? portName = null;
        int? inputIndex = null;
        RadioFrequency? frequency = null;
        RadioMode? mode = null;
        int baudRate = defaultBaudRate;
        double seconds = defaultSeconds;
        string outputDirectory = Path.Combine(Environment.CurrentDirectory, "local", "diagnostics");
        for (int index = 3; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                return await WriteIcom7100CwMonitorUsageErrorAsync(output).ConfigureAwait(false);
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--port", StringComparison.OrdinalIgnoreCase))
            {
                portName = value;
            }
            else if (option.Equals("--baud", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out baudRate) ||
                    baudRate is < 300 or > 921_600)
                {
                    await output.WriteLineAsync("Error: invalid baud rate.").ConfigureAwait(false);
                    return 2;
                }
            }
            else if (option.Equals("--input", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedInput) ||
                    parsedInput <= 0)
                {
                    await output.WriteLineAsync("Error: input must be a positive device number.")
                        .ConfigureAwait(false);
                    return 2;
                }

                inputIndex = parsedInput;
            }
            else if (option.Equals("--seconds", StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out seconds) ||
                    seconds is < 10 or > 86_400)
                {
                    await output.WriteLineAsync("Error: monitor duration must be between 10 and 86400 seconds.")
                        .ConfigureAwait(false);
                    return 2;
                }
            }
            else if (option.Equals("--frequency-hz", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long hertz) ||
                    hertz is < 100_000 or > 500_000_000)
                {
                    await output.WriteLineAsync("Error: invalid frequency in Hz.").ConfigureAwait(false);
                    return 2;
                }

                frequency = new RadioFrequency(hertz);
            }
            else if (option.Equals("--mode", StringComparison.OrdinalIgnoreCase))
            {
                if (!Enum.TryParse(value, ignoreCase: true, out RadioMode parsedMode) ||
                    parsedMode == RadioMode.Data)
                {
                    await output.WriteLineAsync("Error: mode must be CW, CWReverse, USB, LSB, AM, or FM.")
                        .ConfigureAwait(false);
                    return 2;
                }

                mode = parsedMode;
            }
            else if (option.Equals("--output", StringComparison.OrdinalIgnoreCase))
            {
                outputDirectory = value;
            }
            else
            {
                return await WriteIcom7100CwMonitorUsageErrorAsync(output).ConfigureAwait(false);
            }
        }

        if (!IsComPortName(portName) || inputIndex is null || frequency is null || mode is null)
        {
            await output.WriteLineAsync(
                    "Error: specify the COM port, audio input, frequency-hz, and mode explicitly.")
                .ConfigureAwait(false);
            return 2;
        }

        AudioDeviceInfo[] inputs;
        try
        {
            inputs = audioDeviceDiscovery.DiscoverActiveDevices()
                .Where(static device => device.Flow == AudioDeviceFlow.Input)
                .ToArray();
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            await output.WriteLineAsync(
                    $"WASAPI error: {DiagnosticTextSanitizer.Sanitize(exception.Message)}")
                .ConfigureAwait(false);
            return 3;
        }
        if (inputIndex > inputs.Length)
        {
            await output.WriteLineAsync($"Error: input #{inputIndex} was not found.")
                .ConfigureAwait(false);
            return 2;
        }

        AudioDeviceInfo device = inputs[inputIndex.Value - 1];
        await output.WriteLineAsync(
                $"IC-7100 monitor: {frequency}, {mode}, input #{inputIndex}, {seconds:0.###} s.")
            .ConfigureAwait(false);
        await output.WriteLineAsync("Ctrl+C stops receive and restores the radio. PTT/TX is unavailable.")
            .ConfigureAwait(false);

        async ValueTask WriteMessageAsync(CwAudioDecodeResult message) =>
            await output.WriteLineAsync(
                    $"[{message.StartOffset:mm\\:ss\\.fff}] " +
                    $"{message.WordsPerMinute:0.0} WPM, {message.ToneFrequency:0} Hz: {message.Text}")
                .ConfigureAwait(false);

        Icom7100CwMonitorExecution execution = await runner.RunAsync(
                portName!,
                baudRate,
                device,
                TimeSpan.FromSeconds(seconds),
                outputDirectory,
                frequency.Value,
                mode.Value,
                WriteMessageAsync,
                cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Private CAT monitor log: {execution.CatLogPath}")
            .ConfigureAwait(false);
        if (execution.Audio is not null)
        {
            await output.WriteLineAsync($"Private audio monitor log: {execution.Audio.LogPath}")
                .ConfigureAwait(false);
            await output.WriteLineAsync($"Messages found: {execution.Audio.Messages.Count}")
                .ConfigureAwait(false);
            if (execution.Audio.WasCancelled)
            {
                await output.WriteLineAsync(
                        "The monitor was stopped by the user; restoring the radio.")
                    .ConfigureAwait(false);
            }
        }

        await output.WriteLineAsync(
                execution.RestoreSucceeded
                    ? "The original frequency, mode, filter, and SQL were restored."
                    : "WARNING: restoration of the original state was not confirmed.")
            .ConfigureAwait(false);
        if (execution.Success)
        {
            return 0;
        }

        await output.WriteLineAsync($"Monitor ended with an error: {execution.Error ?? "unknown"}")
            .ConfigureAwait(false);
        return 6;
    }

    private static async Task<int> WriteIcom7100CwMonitorUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: radio monitor ic7100 --port <COMn> --input <number> " +
                "--frequency-hz <Hz> --mode <mode> [--baud 19200] [--seconds 600].")
            .ConfigureAwait(false);
        return 2;
    }

    private static Task WriteIcom7100ReceiveAudioProbeUsageErrorAsync(TextWriter output) =>
        output.WriteLineAsync(
            "Error: radio receive-audio-probe ic7100 --port <COMn> --input <number> " +
            "[--baud 19200] [--seconds <1-600>] [--frequency-hz <Hz> --mode <mode>] " +
            "[--output <directory>].");

    private static async Task<int> RunIcom7100ProbeAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        IIcom7100ProbeRunner probeRunner,
        CancellationToken cancellationToken)
    {
        const int defaultBaudRate = 19_200;
        string? portName = null;
        int baudRate = defaultBaudRate;
        string outputDirectory = Path.Combine(Environment.CurrentDirectory, "local", "diagnostics");

        for (int index = 3; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                await WriteIcom7100ProbeUsageErrorAsync(output).ConfigureAwait(false);
                return 2;
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--port", StringComparison.OrdinalIgnoreCase))
            {
                portName = value;
            }
            else if (option.Equals("--baud", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out baudRate) ||
                    baudRate is < 300 or > 921_600)
                {
                    await output.WriteLineAsync("Error: invalid baud rate.").ConfigureAwait(false);
                    return 2;
                }
            }
            else if (option.Equals("--output", StringComparison.OrdinalIgnoreCase))
            {
                outputDirectory = value;
            }
            else
            {
                await WriteIcom7100ProbeUsageErrorAsync(output).ConfigureAwait(false);
                return 2;
            }
        }

        if (!IsComPortName(portName))
        {
            await output.WriteLineAsync("Error: specify a COM port explicitly, for example --port COM999.")
                .ConfigureAwait(false);
            return 2;
        }

        await output.WriteLineAsync("Starting read-only IC-7100 probe.").ConfigureAwait(false);
        await output.WriteLineAsync("PTT/TX is unavailable; DTR/RTS is disabled.")
            .ConfigureAwait(false);

        Icom7100ProbeExecution execution = await probeRunner.RunAsync(
                portName!,
                baudRate,
                outputDirectory,
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"Private CAT log: {execution.LogPath}").ConfigureAwait(false);
        if (execution.Success && execution.Result is not null)
        {
            await output.WriteLineAsync($"IC-7100 responds: {execution.Result.Frequency}, {execution.Result.Mode}")
                .ConfigureAwait(false);
            return 0;
        }

        await output.WriteLineAsync($"Probe failed: {execution.Error ?? "unknown error"}")
            .ConfigureAwait(false);
        return 4;
    }

    private static async Task<int> RunIcom7100CwPreflightAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        IIcom7100CwPreflightRunner runner,
        CancellationToken cancellationToken)
    {
        const int defaultBaudRate = 19_200;
        string? portName = null;
        int baudRate = defaultBaudRate;
        string outputDirectory = Path.Combine(Environment.CurrentDirectory, "local", "diagnostics");
        for (int index = 3; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                return await WriteIcom7100CwPreflightUsageErrorAsync(output).ConfigureAwait(false);
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--port", StringComparison.OrdinalIgnoreCase))
            {
                portName = value;
            }
            else if (option.Equals("--baud", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out baudRate) ||
                    baudRate is < 300 or > 921_600)
                {
                    return await WriteIcom7100CwPreflightUsageErrorAsync(output).ConfigureAwait(false);
                }
            }
            else if (option.Equals("--output", StringComparison.OrdinalIgnoreCase))
            {
                outputDirectory = value;
            }
            else
            {
                return await WriteIcom7100CwPreflightUsageErrorAsync(output).ConfigureAwait(false);
            }
        }

        if (!IsComPortName(portName))
        {
            await output.WriteLineAsync("Error: specify a COM port explicitly, for example --port COM999.")
                .ConfigureAwait(false);
            return 2;
        }

        await output.WriteLineAsync("Starting read-only IC-7100 CW preflight.")
            .ConfigureAwait(false);
        await output.WriteLineAsync("CI-V writes, command 17, PTT, and TX are unavailable.")
            .ConfigureAwait(false);
        Icom7100CwPreflightExecution execution = await runner.RunAsync(
                portName!,
                baudRate,
                outputDirectory,
                cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Private preflight log: {execution.LogPath}")
            .ConfigureAwait(false);
        if (!execution.Success || execution.State is null)
        {
            await output.WriteLineAsync($"Preflight failed: {execution.Error ?? "unknown error"}")
                .ConfigureAwait(false);
            return 4;
        }

        await output.WriteLineAsync(
                $"CW state is readable: mode {execution.State.Mode.Mode}, " +
                $"Break-In {execution.State.BreakInMode}, key speed level {execution.State.KeySpeedLevel}.")
            .ConfigureAwait(false);
        await output.WriteLineAsync("Preflight PASS. Radio settings were not changed.")
            .ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> WriteIcom7100CwPreflightUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: radio cw-preflight ic7100 --port <COMn> " +
                "[--baud 19200] [--output <directory>].")
            .ConfigureAwait(false);
        return 2;
    }

    private static async Task<int> RunIcom7100CwTransmitTestAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        IIcom7100CwTransmitTestRunner runner,
        CancellationToken cancellationToken)
    {
        const int defaultBaudRate = 19_200;
        const int defaultWordsPerMinute = 15;
        const string requiredConfirmation = "RF_TX_AUTHORIZED";
        string? portName = null;
        string? stationCallsign = null;
        string? confirmation = null;
        int baudRate = defaultBaudRate;
        int wordsPerMinute = defaultWordsPerMinute;
        RadioFrequency? frequency = null;
        string outputDirectory = Path.Combine(Environment.CurrentDirectory, "local", "diagnostics");
        for (int index = 3; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                return await WriteIcom7100CwTransmitTestUsageErrorAsync(output).ConfigureAwait(false);
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--port", StringComparison.OrdinalIgnoreCase))
            {
                portName = value;
            }
            else if (option.Equals("--baud", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out baudRate) ||
                    baudRate is < 300 or > 921_600)
                {
                    return await WriteIcom7100CwTransmitTestUsageErrorAsync(output)
                        .ConfigureAwait(false);
                }
            }
            else if (option.Equals("--frequency-hz", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long hertz))
                {
                    return await WriteIcom7100CwTransmitTestUsageErrorAsync(output)
                        .ConfigureAwait(false);
                }

                try
                {
                    frequency = new RadioFrequency(hertz);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return await WriteIcom7100CwTransmitTestUsageErrorAsync(output)
                        .ConfigureAwait(false);
                }
            }
            else if (option.Equals("--station-call", StringComparison.OrdinalIgnoreCase))
            {
                stationCallsign = value.Trim().ToUpperInvariant();
            }
            else if (option.Equals("--wpm", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(
                        value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out wordsPerMinute) ||
                    wordsPerMinute is < 10 or > 20)
                {
                    return await WriteIcom7100CwTransmitTestUsageErrorAsync(output)
                        .ConfigureAwait(false);
                }
            }
            else if (option.Equals("--confirm", StringComparison.OrdinalIgnoreCase))
            {
                confirmation = value;
            }
            else if (option.Equals("--output", StringComparison.OrdinalIgnoreCase))
            {
                outputDirectory = value;
            }
            else
            {
                return await WriteIcom7100CwTransmitTestUsageErrorAsync(output).ConfigureAwait(false);
            }
        }

        if (!IsComPortName(portName) ||
            frequency is null ||
            !IsValidTestCallsign(stationCallsign) ||
            !string.Equals(confirmation, requiredConfirmation, StringComparison.Ordinal))
        {
            return await WriteIcom7100CwTransmitTestUsageErrorAsync(output).ConfigureAwait(false);
        }

        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency.Value);
        if (band is null || frequency.Value < band.CwStart || frequency.Value > band.CwEnd)
        {
            await output.WriteLineAsync(
                    "DENIED: frequency is outside the reference IARU Region 1 CW segment.")
                .ConfigureAwait(false);
            return 2;
        }

        string message = $"VVV DE {stationCallsign} TEST";
        await output.WriteLineAsync("WARNING: real RF transmission is starting.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"Test: {frequency}, {band.Name}, {wordsPerMinute} WPM, " +
                $"RF power raw {Icom7100CwTestOptions.DefaultLowRfPowerLevel}/255.")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Message: {message}").ConfigureAwait(false);
        await output.WriteLineAsync("Ctrl+C requests immediate CW stop and restoration.")
            .ConfigureAwait(false);

        Icom7100CwTransmitTestExecution execution = await runner.RunAsync(
                portName!,
                baudRate,
                frequency.Value,
                message,
                wordsPerMinute,
                outputDirectory,
                cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Private TX test log: {execution.LogPath}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                execution.RestoreSucceeded
                    ? "Original frequency, mode/filter, Break-In, key speed, and RF power were restored."
                    : "WARNING: full state restoration was not confirmed.")
            .ConfigureAwait(false);
        if (execution.Success)
        {
            await output.WriteLineAsync("Controlled CW transmit test: PASS.").ConfigureAwait(false);
            return 0;
        }

        await output.WriteLineAsync($"TX test ended with an error: {execution.Error ?? "unknown"}")
            .ConfigureAwait(false);
        return execution.WasCancelled ? 130 : 7;
    }

    private static bool IsValidTestCallsign(string? callsign) =>
        !string.IsNullOrWhiteSpace(callsign) &&
        callsign.Length is >= 3 and <= 15 &&
        callsign.Any(static character => character is >= 'A' and <= 'Z') &&
        callsign.Any(static character => character is >= '0' and <= '9') &&
        callsign.All(static character =>
            character is >= 'A' and <= 'Z' or >= '0' and <= '9' or '/');

    private static async Task<int> RunIcom7100ManualCwTransmitAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        IIcom7100CwTransmitTestRunner runner,
        CancellationToken cancellationToken)
    {
        const string requiredConfirmation = "CW_SEND_AUTHORIZED";
        string? portName = null;
        string? stationCallsign = null;
        string? message = null;
        string? confirmation = null;
        int baudRate = 19_200;
        int wordsPerMinute = 18;
        RadioFrequency? frequency = null;
        string outputDirectory = Path.Combine(Environment.CurrentDirectory, "local", "diagnostics");
        for (int index = 3; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                return await WriteIcom7100ManualCwTransmitUsageErrorAsync(output).ConfigureAwait(false);
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--port", StringComparison.OrdinalIgnoreCase))
            {
                portName = value;
            }
            else if (option.Equals("--baud", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedBaud) &&
                parsedBaud is >= 300 and <= 921_600)
            {
                baudRate = parsedBaud;
            }
            else if (option.Equals("--frequency-hz", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long hertz))
            {
                try
                {
                    frequency = new RadioFrequency(hertz);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return await WriteIcom7100ManualCwTransmitUsageErrorAsync(output).ConfigureAwait(false);
                }
            }
            else if (option.Equals("--station-call", StringComparison.OrdinalIgnoreCase))
            {
                stationCallsign = value.Trim().ToUpperInvariant();
            }
            else if (option.Equals("--text", StringComparison.OrdinalIgnoreCase))
            {
                message = value;
            }
            else if (option.Equals("--wpm", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedWpm) &&
                parsedWpm is >= 10 and <= 30)
            {
                wordsPerMinute = parsedWpm;
            }
            else if (option.Equals("--confirm", StringComparison.OrdinalIgnoreCase))
            {
                confirmation = value;
            }
            else if (option.Equals("--output", StringComparison.OrdinalIgnoreCase))
            {
                outputDirectory = value;
            }
            else
            {
                return await WriteIcom7100ManualCwTransmitUsageErrorAsync(output).ConfigureAwait(false);
            }
        }

        if (!IsComPortName(portName) ||
            frequency is null ||
            !IsValidTestCallsign(stationCallsign) ||
            !string.Equals(confirmation, requiredConfirmation, StringComparison.Ordinal))
        {
            return await WriteIcom7100ManualCwTransmitUsageErrorAsync(output).ConfigureAwait(false);
        }

        MorseKeyingPlan plan;
        try
        {
            plan = MorseKeyingEncoder.Encode(message ?? string.Empty, wordsPerMinute);
            _ = Icom7100Civ.CreateSendCwMessageFrame(plan.Text);
        }
        catch (ArgumentException exception)
        {
            await output.WriteLineAsync($"DENIED: {exception.Message}").ConfigureAwait(false);
            return 2;
        }

        if (!plan.Text.Contains(stationCallsign!, StringComparison.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("DENIED: transmitted text must contain the station callsign.")
                .ConfigureAwait(false);
            return 2;
        }

        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency.Value);
        if (band is null || frequency.Value < band.CwStart || frequency.Value > band.CwEnd)
        {
            await output.WriteLineAsync(
                    "DENIED: frequency is outside the reference IARU Region 1 CW segment.")
                .ConfigureAwait(false);
            return 2;
        }

        await output.WriteLineAsync("WARNING: manual real RF transmission is starting.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"TX: {frequency}, {band.Name}, {wordsPerMinute} WPM, " +
                $"RF power raw {Icom7100CwTestOptions.DefaultLowRfPowerLevel}/255.")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Message: {plan.Text}").ConfigureAwait(false);
        await output.WriteLineAsync("Ctrl+C requests immediate CW stop and restoration.")
            .ConfigureAwait(false);

        Icom7100CwTransmitTestExecution execution = await runner.RunAsync(
                portName!,
                baudRate,
                frequency.Value,
                plan.Text,
                wordsPerMinute,
                outputDirectory,
                cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Private CW TX log: {execution.LogPath}").ConfigureAwait(false);
        await output.WriteLineAsync(
                execution.RestoreSucceeded
                    ? "Original frequency, mode/filter, Break-In, key speed, and RF power were restored."
                    : "WARNING: full state restoration was not confirmed.")
            .ConfigureAwait(false);
        if (execution.Success)
        {
            await output.WriteLineAsync("Manual CW transmission: PASS.").ConfigureAwait(false);
            return 0;
        }

        await output.WriteLineAsync($"Transmission ended with an error: {execution.Error ?? "unknown"}")
            .ConfigureAwait(false);
        return execution.WasCancelled ? 130 : 7;
    }

    private static async Task<int> WriteIcom7100ManualCwTransmitUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: radio send-cw ic7100 --port <COMn> --frequency-hz <Hz> " +
                "--station-call <call> --text <message> [--baud 19200] [--wpm <10-30>] " +
                "--confirm CW_SEND_AUTHORIZED [--output <directory>].")
            .ConfigureAwait(false);
        return 2;
    }

    private static async Task<int> WriteIcom7100CwTransmitTestUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: radio transmit-test ic7100 --port <COMn> --frequency-hz <Hz> " +
                "--station-call <call> [--baud 19200] [--wpm <10-20>] " +
                "--confirm RF_TX_AUTHORIZED [--output <directory>].")
            .ConfigureAwait(false);
        return 2;
    }

    private static bool IsComPortName(string? portName) =>
        !string.IsNullOrWhiteSpace(portName) &&
        portName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
        int.TryParse(portName.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out int portNumber) &&
        portNumber > 0;

    private static Task WriteIcom7100ProbeUsageErrorAsync(TextWriter output) =>
        output.WriteLineAsync(
            "Error: radio probe ic7100 --port <COMn> [--baud <rate>] [--output <directory>].");

    private static async Task<int> RunDoctorAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        ISerialPortDiscovery serialPortDiscovery,
        IAudioDeviceDiscovery audioDeviceDiscovery,
        CancellationToken cancellationToken)
    {
        string outputDirectory;
        if (args.Count == 1)
        {
            outputDirectory = Path.Combine(Environment.CurrentDirectory, "local", "diagnostics");
        }
        else if (args.Count == 3 && args[1].Equals("--output", StringComparison.OrdinalIgnoreCase))
        {
            outputDirectory = args[2];
        }
        else
        {
            await output.WriteLineAsync("Error: use doctor [--output <directory>].")
                .ConfigureAwait(false);
            return 2;
        }

        DoctorService doctor = new(serialPortDiscovery, audioDeviceDiscovery, TimeProvider.System);
        DoctorReport report = doctor.CreateReport(outputDirectory);

        try
        {
            string reportPath = await DoctorReportWriter.WriteAsync(
                    report,
                    outputDirectory,
                    cancellationToken)
                .ConfigureAwait(false);

            await output.WriteLineAsync("Diagnostics completed.").ConfigureAwait(false);
            await output.WriteLineAsync($"Private report: {reportPath}").ConfigureAwait(false);
            await output.WriteLineAsync(
                    report.HasFailures
                        ? "Result: critical problems were detected."
                        : report.HasWarnings
                            ? "Result: ready with warnings."
                            : "Result: all checks passed.")
                .ConfigureAwait(false);
            return report.HasFailures ? 3 : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await output.WriteLineAsync(
                    $"Could not write the report: {DiagnosticTextSanitizer.Sanitize(exception.Message)}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task WriteSerialDevicesAsync(
        ISerialPortDiscovery discovery,
        TextWriter output)
    {
        IReadOnlyList<SerialPortDevice> devices = discovery.Discover();
        await output.WriteLineAsync("Serial ports:").ConfigureAwait(false);

        if (devices.Count == 0)
        {
            await output.WriteLineAsync("  none found").ConfigureAwait(false);
            return;
        }

        foreach (SerialPortDevice device in devices)
        {
            await output.WriteLineAsync($"  {device.PortName}").ConfigureAwait(false);
        }
    }

    private static async Task WriteAudioDevicesAsync(
        IAudioDeviceDiscovery discovery,
        TextWriter output)
    {
        IReadOnlyList<AudioDeviceInfo> devices = discovery.DiscoverActiveDevices();
        await output.WriteLineAsync("Active WASAPI devices:").ConfigureAwait(false);

        if (devices.Count == 0)
        {
            await output.WriteLineAsync("  none found").ConfigureAwait(false);
            return;
        }

        foreach (IGrouping<AudioDeviceFlow, AudioDeviceInfo> group in devices.GroupBy(static x => x.Flow))
        {
            await output.WriteLineAsync($"  {group.Key}:").ConfigureAwait(false);
            int deviceIndex = 1;
            foreach (AudioDeviceInfo device in group)
            {
                string defaultMarker = device.IsDefault ? " [default]" : string.Empty;
                await output.WriteLineAsync($"    [{deviceIndex}] {device.DisplayName}{defaultMarker}")
                    .ConfigureAwait(false);
                deviceIndex++;
            }
        }
    }

    private static bool IsHelp(IReadOnlyList<string> args) =>
        args.Count == 1 && args[0] is "--help" or "-h" or "help";

    private static bool Matches(IReadOnlyList<string> args, string first, string second) =>
        args.Count == 2 &&
        args[0].Equals(first, StringComparison.OrdinalIgnoreCase) &&
        args[1].Equals(second, StringComparison.OrdinalIgnoreCase);

    private static async Task WriteStateAsync(
        SimulatedRadio radio,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        RadioState state = await radio.GetStateAsync(cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync($"Radio: {radio.DisplayName}").ConfigureAwait(false);
        await output.WriteLineAsync($"Connected: {state.IsConnected}").ConfigureAwait(false);
        await output.WriteLineAsync($"Frequency: {state.Frequency}").ConfigureAwait(false);
        await output.WriteLineAsync($"Mode: {state.Mode}").ConfigureAwait(false);
        await output.WriteLineAsync("TX capability: disabled").ConfigureAwait(false);
    }

    private static Task WriteHelpAsync(TextWriter output) =>
        output.WriteAsync(CliText.Get("help"));
}
