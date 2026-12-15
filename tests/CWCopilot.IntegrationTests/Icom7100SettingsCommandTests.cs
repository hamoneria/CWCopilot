using CWCopilot.Audio.Discovery;
using CWCopilot.Cli;
using CWCopilot.Runtime.Settings;
using CWCopilot.Storage.Settings;

namespace CWCopilot.IntegrationTests;

public sealed class Icom7100SettingsCommandTests
{
    [Fact]
    public async Task SetStoresEndpointIdButShowDoesNotExposeIt()
    {
        string directory = CreateDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "settings", "ic7100.json"));
            Icom7100SettingsCommand command = new(
                store,
                new FakeAudioDiscovery(),
                Path.Combine(directory, "diagnostics"));
            StringWriter output = new();

            int exitCode = await command.RunAsync(
                [
                    "settings", "ic7100", "set",
                    "--port", "COM999",
                    "--input", "1",
                    "--station-call", "XX0TEST",
                    "--tx-bands", "2 m,20 m"
                ],
                output);
            Icom7100Settings? settings = await store.LoadAsync();
            output.GetStringBuilder().Clear();
            int showExitCode = await command.RunAsync(["settings", "ic7100", "show"], output);

            Assert.Equal(0, exitCode);
            Assert.Equal(0, showExitCode);
            Assert.Equal("synthetic-private-endpoint-id", settings?.AudioInputId);
            Assert.Equal(
                ["20 m", "2 m"],
                Assert.IsType<string[]>(settings?.AllowedTransmitBands));
            Assert.Contains("20 m, 2 m", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-private-endpoint-id", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RejectsUnknownTransmitBandWithoutChangingProfile()
    {
        string directory = CreateDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "settings", "ic7100.json"));
            await store.SaveAsync(
                new Icom7100Settings(PortName: "COM999", AllowedTransmitBands: ["20 m"]));
            Icom7100SettingsCommand command = new(
                store,
                new FakeAudioDiscovery(),
                Path.Combine(directory, "diagnostics"));

            int exitCode = await command.RunAsync(
                ["settings", "ic7100", "set", "--tx-bands", "synthetic band"],
                TextWriter.Null);
            Icom7100Settings? settings = await store.LoadAsync();

            Assert.Equal(2, exitCode);
            Assert.Equal(["20 m"], Assert.IsType<string[]>(settings?.AllowedTransmitBands));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MigrateRecoversDefaultsFromSyntheticPrivateLogsIdempotently()
    {
        string directory = CreateDirectory();
        string diagnostics = Path.Combine(directory, "diagnostics");
        Directory.CreateDirectory(diagnostics);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(diagnostics, "cwcopilot-ic7100-cw-transmit-test-synthetic.log"),
                """
                Port: COM999
                Baud: 19200
                Test frequency: 14.060000 MHz
                Message: VVV DE XX0TEST TEST
                Result: PASS
                """);
            await File.WriteAllTextAsync(
                Path.Combine(diagnostics, "cwcopilot-ic7100-cw-monitor-synthetic.log"),
                """
                Port: COM999
                Audio device: Synthetic USB Audio CODEC
                Configured state: 145.500000 MHz, Fm, filter 1, SQL 0
                Result: PASS
                """);
            Icom7100SettingsStore store = new(Path.Combine(directory, "settings", "ic7100.json"));
            Icom7100SettingsCommand command = new(store, new FakeAudioDiscovery(), diagnostics);

            int exitCode = await command.RunAsync(["settings", "ic7100", "migrate"], TextWriter.Null);
            int secondExitCode = await command.RunAsync(["settings", "ic7100", "migrate"], TextWriter.Null);
            Icom7100Settings? settings = await store.LoadAsync();

            Assert.Equal(0, exitCode);
            Assert.Equal(0, secondExitCode);
            Assert.Equal("COM999", settings?.PortName);
            Assert.Equal(1, settings?.AudioInputIndex);
            Assert.Equal("XX0TEST", settings?.StationCallsign);
            Assert.Equal(145_500_000, settings?.LastReceiveFrequencyHz);
            Assert.Equal("Fm", settings?.LastReceiveMode);
            Assert.Equal(14_060_000, settings?.LastTransmitFrequencyHz);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MigrateCompletesExistingCatOnlyProfileWithSavedAudioDevice()
    {
        string directory = CreateDirectory();
        string diagnostics = Path.Combine(directory, "diagnostics");
        Directory.CreateDirectory(diagnostics);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(diagnostics, "cwcopilot-ic7100-cw-monitor-synthetic.log"),
                """
                Port: COM999
                Audio device: Synthetic USB Audio CODEC
                Configured state: 145.500000 MHz, Fm, filter 1, SQL 0
                Result: PASS
                """);
            Icom7100SettingsStore store = new(Path.Combine(directory, "settings", "ic7100.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999", BaudRate: 19_200));
            Icom7100SettingsCommand command = new(store, new FakeAudioDiscovery(), diagnostics);

            int exitCode = await command.RunAsync(
                ["settings", "ic7100", "migrate"],
                TextWriter.Null);
            Icom7100Settings? settings = await store.LoadAsync();

            Assert.Equal(0, exitCode);
            Assert.Equal("COM999", settings?.PortName);
            Assert.Equal(1, settings?.AudioInputIndex);
            Assert.Equal("synthetic-private-endpoint-id", settings?.AudioInputId);
            Assert.Equal("Synthetic USB Audio CODEC", settings?.AudioInputDisplayName);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MigrateCompletesCatOnlyProfileFromSingleKnownRadioInput()
    {
        string directory = CreateDirectory();
        string diagnostics = Path.Combine(directory, "diagnostics");
        Directory.CreateDirectory(diagnostics);
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "settings", "ic7100.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999", BaudRate: 19_200));
            Icom7100SettingsCommand command = new(store, new FakeAudioDiscovery(), diagnostics);

            int exitCode = await command.RunAsync(
                ["settings", "ic7100", "migrate"],
                TextWriter.Null);
            Icom7100Settings? settings = await store.LoadAsync();

            Assert.Equal(0, exitCode);
            Assert.Equal(1, settings?.AudioInputIndex);
            Assert.Equal("synthetic-private-endpoint-id", settings?.AudioInputId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GetAudioInputUsesEndpointIdWhenDeviceOrderChanges()
    {
        string directory = CreateDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "settings", "ic7100.json"));
            await store.SaveAsync(
                new Icom7100Settings(
                    AudioInputIndex: 1,
                    AudioInputId: "synthetic-private-endpoint-id",
                    AudioInputDisplayName: "Synthetic USB Audio CODEC"));
            Icom7100SettingsCommand command = new(
                store,
                new ReorderedAudioDiscovery(),
                Path.Combine(directory, "diagnostics"));
            StringWriter output = new();

            int exitCode = await command.RunAsync(
                ["settings", "ic7100", "get", "audio-input"],
                output);

            Assert.Equal(0, exitCode);
            Assert.Equal("2", output.ToString().Trim());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-settings-command-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class FakeAudioDiscovery : IAudioDeviceDiscovery
    {
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() =>
        [
            new AudioDeviceInfo(
                "synthetic-private-endpoint-id",
                "Synthetic USB Audio CODEC",
                AudioDeviceFlow.Input,
                isDefault: true)
        ];
    }

    private sealed class ReorderedAudioDiscovery : IAudioDeviceDiscovery
    {
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() =>
        [
            new AudioDeviceInfo(
                "synthetic-other-endpoint-id",
                "Synthetic Other Input",
                AudioDeviceFlow.Input,
                isDefault: false),
            new AudioDeviceInfo(
                "synthetic-private-endpoint-id",
                "Synthetic USB Audio CODEC",
                AudioDeviceFlow.Input,
                isDefault: true)
        ];
    }
}
