using System.Globalization;
using CWCopilot.Audio.Discovery;
using CWCopilot.Domain.Radio;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Runtime.Settings;

public sealed class Icom7100SettingsCommand(
    Icom7100SettingsStore store,
    IAudioDeviceDiscovery audioDeviceDiscovery,
    string diagnosticsDirectory)
{
    private readonly string _diagnosticsDirectory = Path.GetFullPath(diagnosticsDirectory);

    public async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        if (args.Count < 3)
        {
            return await WriteUsageAsync(output).ConfigureAwait(false);
        }

        if (args[2].Equals("show", StringComparison.OrdinalIgnoreCase) && args.Count == 3)
        {
            return await ShowAsync(output, cancellationToken).ConfigureAwait(false);
        }

        if (args[2].Equals("get", StringComparison.OrdinalIgnoreCase) && args.Count == 4)
        {
            return await GetAsync(args[3], output, cancellationToken).ConfigureAwait(false);
        }

        if (args[2].Equals("set", StringComparison.OrdinalIgnoreCase))
        {
            return await SetAsync(args, output, cancellationToken).ConfigureAwait(false);
        }

        if (args[2].Equals("migrate", StringComparison.OrdinalIgnoreCase) && args.Count == 3)
        {
            return await MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        return await WriteUsageAsync(output).ConfigureAwait(false);
    }

    private async Task<int> ShowAsync(TextWriter output, CancellationToken cancellationToken)
    {
        Icom7100Settings? settings = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            await output.WriteLineAsync("The local IC-7100 profile has not been created.")
                .ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync("Private local IC-7100 profile:").ConfigureAwait(false);
        await output.WriteLineAsync($"  COM port: {settings.PortName ?? "-"}").ConfigureAwait(false);
        await output.WriteLineAsync($"  CI-V baud: {settings.BaudRate}").ConfigureAwait(false);
        await output.WriteLineAsync($"  Audio input: {settings.AudioInputDisplayName ?? "-"}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"  Audio input number: {settings.AudioInputIndex?.ToString(CultureInfo.InvariantCulture) ?? "-"}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"  Callsign: {settings.StationCallsign ?? "-"}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"  Antenna TX bands: {FormatTransmitBands(settings.AllowedTransmitBands)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync("The file is stored in local/settings and excluded from Git.")
            .ConfigureAwait(false);
        return 0;
    }

    private async Task<int> GetAsync(
        string field,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        Icom7100Settings? settings = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            return 1;
        }

        string? value = field.ToLowerInvariant() switch
        {
            "port" => settings.PortName,
            "baud" => settings.BaudRate.ToString(CultureInfo.InvariantCulture),
            "audio-input" => ResolveAudioInputIndex(settings)?.ToString(CultureInfo.InvariantCulture),
            "station-call" => settings.StationCallsign,
            "rx-frequency" => settings.LastReceiveFrequencyHz?.ToString(CultureInfo.InvariantCulture),
            "rx-mode" => settings.LastReceiveMode,
            "tx-frequency" => settings.LastTransmitFrequencyHz?.ToString(CultureInfo.InvariantCulture),
            "tx-bands" => settings.AllowedTransmitBands is { Length: > 0 }
                ? string.Join(',', settings.AllowedTransmitBands)
                : null,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(value))
        {
            return 1;
        }

        await output.WriteLineAsync(value).ConfigureAwait(false);
        return 0;
    }

    private async Task<int> SetAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        if ((args.Count - 3) % 2 != 0 || args.Count == 3)
        {
            return await WriteUsageAsync(output).ConfigureAwait(false);
        }

        Icom7100Settings current = await store.LoadAsync(cancellationToken).ConfigureAwait(false) ?? new();
        string? port = current.PortName;
        int baud = current.BaudRate;
        int? audioInputIndex = current.AudioInputIndex;
        string? audioInputId = current.AudioInputId;
        string? audioInputName = current.AudioInputDisplayName;
        string? stationCall = current.StationCallsign;
        long? rxFrequency = current.LastReceiveFrequencyHz;
        string? rxMode = current.LastReceiveMode;
        long? txFrequency = current.LastTransmitFrequencyHz;
        string[] allowedTransmitBands = TransmitBandPolicy.Normalize(current.AllowedTransmitBands);

        for (int index = 3; index < args.Count; index += 2)
        {
            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--port", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsComPort(value))
                {
                    return await WriteValueErrorAsync(output, "invalid COM port.").ConfigureAwait(false);
                }

                port = value.ToUpperInvariant();
            }
            else if (option.Equals("--baud", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out baud) ||
                    baud is < 300 or > 921_600)
                {
                    return await WriteValueErrorAsync(output, "invalid baud rate.").ConfigureAwait(false);
                }
            }
            else if (option.Equals("--input", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedInput) ||
                    parsedInput <= 0)
                {
                    return await WriteValueErrorAsync(output, "invalid audio input number.")
                        .ConfigureAwait(false);
                }

                AudioDeviceInfo[] inputs = DiscoverInputs();
                if (parsedInput > inputs.Length)
                {
                    return await WriteValueErrorAsync(output, $"audio input #{parsedInput} was not found.")
                        .ConfigureAwait(false);
                }

                AudioDeviceInfo device = inputs[parsedInput - 1];
                audioInputIndex = parsedInput;
                audioInputId = device.Id;
                audioInputName = device.DisplayName;
            }
            else if (option.Equals("--station-call", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsCallsign(value))
                {
                    return await WriteValueErrorAsync(output, "invalid callsign.").ConfigureAwait(false);
                }

                stationCall = value.ToUpperInvariant();
            }
            else if (option.Equals("--rx-frequency", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryFrequency(value, out long parsedFrequency))
                {
                    return await WriteValueErrorAsync(output, "invalid receive frequency.")
                        .ConfigureAwait(false);
                }

                rxFrequency = parsedFrequency;
            }
            else if (option.Equals("--rx-mode", StringComparison.OrdinalIgnoreCase))
            {
                if (!Enum.TryParse(value, ignoreCase: true, out RadioMode parsedMode) || parsedMode == RadioMode.Data)
                {
                    return await WriteValueErrorAsync(output, "invalid receive mode.")
                        .ConfigureAwait(false);
                }

                rxMode = parsedMode.ToString();
            }
            else if (option.Equals("--tx-frequency", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryFrequency(value, out long parsedFrequency))
                {
                    return await WriteValueErrorAsync(output, "invalid transmit frequency.")
                        .ConfigureAwait(false);
                }

                txFrequency = parsedFrequency;
            }
            else if (option.Equals("--tx-bands", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    allowedTransmitBands = value.Equals("none", StringComparison.OrdinalIgnoreCase)
                        ? []
                        : TransmitBandPolicy.Normalize(
                            value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                }
                catch (ArgumentException)
                {
                    return await WriteValueErrorAsync(output, "unknown TX band.")
                        .ConfigureAwait(false);
                }
            }
            else
            {
                return await WriteUsageAsync(output).ConfigureAwait(false);
            }
        }

        Icom7100Settings updated = new(
            port,
            baud,
            audioInputIndex,
            audioInputId,
            audioInputName,
            stationCall,
            rxFrequency,
            rxMode,
            txFrequency,
            allowedTransmitBands);
        await store.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync("The local IC-7100 profile was updated.")
            .ConfigureAwait(false);
        return 0;
    }

    private async Task<int> MigrateAsync(CancellationToken cancellationToken)
    {
        Icom7100Settings? current = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!Directory.Exists(_diagnosticsDirectory))
        {
            return 0;
        }

        string? port = current?.PortName;
        int baud = current?.BaudRate ?? 19_200;
        string? call = current?.StationCallsign;
        long? txFrequency = current?.LastTransmitFrequencyHz;
        string? audioName = current?.AudioInputDisplayName;
        long? rxFrequency = current?.LastReceiveFrequencyHz;
        string? rxMode = current?.LastReceiveMode;

        string? transmitLog = new[]
            {
                FindNewest("cwcopilot-ic7100-cw-send-*.log"),
                FindNewest("cwcopilot-ic7100-cw-transmit-test-*.log")
            }
            .Where(static path => path is not null)
            .OrderByDescending(path => File.GetLastWriteTimeUtc(path!))
            .FirstOrDefault();
        if (transmitLog is not null)
        {
            string[] lines = await File.ReadAllLinesAsync(transmitLog, cancellationToken).ConfigureAwait(false);
            port ??= ReadValue(lines, "Port:");
            if (current is null &&
                int.TryParse(ReadValue(lines, "Baud:"), NumberStyles.None, CultureInfo.InvariantCulture, out int parsedBaud))
            {
                baud = parsedBaud;
            }

            txFrequency ??= ParseMhz(
                ReadValue(lines, "Transmit frequency:") ?? ReadValue(lines, "Test frequency:"));
            string? message = ReadValue(lines, "Message:");
            if (call is null && message is not null &&
                message.StartsWith("VVV DE ", StringComparison.OrdinalIgnoreCase) &&
                message.EndsWith(" TEST", StringComparison.OrdinalIgnoreCase))
            {
                call = message[7..^5].Trim().ToUpperInvariant();
            }
        }

        string? receiveLog = FindNewest("cwcopilot-ic7100-cw-monitor-*.log") ??
            FindNewest("cwcopilot-ic7100-receive-audio-*.log");
        if (receiveLog is not null)
        {
            string[] lines = await File.ReadAllLinesAsync(receiveLog, cancellationToken).ConfigureAwait(false);
            port ??= ReadValue(lines, "Port:");
            audioName ??= ReadValue(lines, "Audio device:");
            string? configured = ReadValue(lines, "Configured state:");
            if (configured is not null)
            {
                string[] parts = configured.Split(',', StringSplitOptions.TrimEntries);
                rxFrequency ??= ParseMhz(parts.ElementAtOrDefault(0));
                rxMode ??= parts.ElementAtOrDefault(1);
            }
        }

        AudioDeviceInfo[] inputs = DiscoverInputs();
        AudioDeviceInfo? audioDevice = RadioAudioInputSelector.Select(
            inputs,
            current?.AudioInputId,
            audioName,
            current?.AudioInputIndex);
        int? audioIndex = audioDevice is null
            ? current?.AudioInputIndex
            : Array.IndexOf(inputs, audioDevice) + 1;

        if (current is null && port is null && audioDevice is null && call is null)
        {
            return 0;
        }

        Icom7100Settings updated = new(
            port,
            baud,
            audioIndex,
            audioDevice?.Id ?? current?.AudioInputId,
            audioDevice?.DisplayName ?? audioName,
            call,
            rxFrequency,
            NormalizeMode(rxMode),
            txFrequency,
            current?.AllowedTransmitBands);
        if (updated != current)
        {
            await store.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
        }

        return 0;
    }

    private AudioDeviceInfo[] DiscoverInputs() => audioDeviceDiscovery.DiscoverActiveDevices()
        .Where(static device => device.Flow == AudioDeviceFlow.Input)
        .ToArray();

    private int? ResolveAudioInputIndex(Icom7100Settings settings)
    {
        AudioDeviceInfo[] inputs;
        try
        {
            inputs = DiscoverInputs();
        }
        catch (Exception)
        {
            return settings.AudioInputIndex;
        }

        int index = string.IsNullOrWhiteSpace(settings.AudioInputId)
            ? -1
            : Array.FindIndex(
                inputs,
                device => device.Id.Equals(settings.AudioInputId, StringComparison.Ordinal));
        if (index < 0 && !string.IsNullOrWhiteSpace(settings.AudioInputDisplayName))
        {
            index = Array.FindIndex(
                inputs,
                device => device.DisplayName.Equals(
                    settings.AudioInputDisplayName,
                    StringComparison.OrdinalIgnoreCase));
        }

        return index >= 0 ? index + 1 : settings.AudioInputIndex;
    }

    private string? FindNewest(string pattern) => Directory.EnumerateFiles(_diagnosticsDirectory, pattern)
        .OrderByDescending(File.GetLastWriteTimeUtc)
        .FirstOrDefault();

    private static string? ReadValue(IEnumerable<string> lines, string prefix) => lines
        .FirstOrDefault(line => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?
        [prefix.Length..]
        .Trim();

    private static long? ParseMhz(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string number = value.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        return decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal mhz)
            ? decimal.ToInt64(mhz * 1_000_000m)
            : null;
    }

    private static string? NormalizeMode(string? value) =>
        Enum.TryParse(value, ignoreCase: true, out RadioMode mode) && mode != RadioMode.Data
            ? mode.ToString()
            : null;

    private static bool IsComPort(string value) =>
        value.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
        int.TryParse(value.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        number > 0;

    private static bool IsCallsign(string value) =>
        value.Length is >= 3 and <= 16 &&
        value.Any(char.IsLetter) &&
        value.Any(char.IsDigit) &&
        value.All(static character => char.IsAsciiLetterOrDigit(character) || character == '/');

    private static bool TryFrequency(string value, out long frequency) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out frequency) &&
            frequency is >= 100_000 and <= 500_000_000;

    private static string FormatTransmitBands(IEnumerable<string>? bands)
    {
        string[] normalized = TransmitBandPolicy.Normalize(bands);
        return normalized.Length == 0
            ? "not configured - TX is blocked"
            : string.Join(", ", normalized);
    }

    private static async Task<int> WriteValueErrorAsync(TextWriter output, string message)
    {
        await output.WriteLineAsync($"Error: {message}").ConfigureAwait(false);
        return 2;
    }

    private static async Task<int> WriteUsageAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: settings ic7100 show|get <field>|migrate|set [--port <COMn>] " +
                "[--baud <rate>] [--input <number>] [--station-call <call>] " +
                "[--rx-frequency <Hz>] [--rx-mode <mode>] [--tx-frequency <Hz>] " +
                "[--tx-bands <comma-separated names|none>].")
            .ConfigureAwait(false);
        return 2;
    }
}
