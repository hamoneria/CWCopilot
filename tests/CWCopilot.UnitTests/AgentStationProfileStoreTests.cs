using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class AgentStationProfileStoreTests
{
    [Fact]
    public async Task MigratesLegacyHardwareAndOperatorIntoDefaultStation()
    {
        string directory = CreateDirectory();
        try
        {
            string hardwarePath = Path.Combine(directory, "ic7100.json");
            string operatorPath = Path.Combine(directory, "operator.json");
            await new Icom7100SettingsStore(hardwarePath).SaveAsync(
                new Icom7100Settings(
                    PortName: "COM999",
                    AudioInputId: "synthetic-audio",
                    AudioInputDisplayName: "Synthetic USB Audio",
                    AllowedTransmitBands: ["20 m"]));
            await new OperatorProfileStore(operatorPath).SaveAsync(
                new OperatorProfile("XX0TEST", qth: "TESTVILLE"));
            using AgentStationProfileStore store = new(
                Path.Combine(directory, "station-profiles.json"),
                hardwarePath,
                operatorPath);

            ActiveAgentStationProfile active = await store.GetActiveAsync();
            AgentStationProfilesResponse profiles = await store.GetProfilesAsync();

            Assert.Equal("default", active.Id);
            Assert.Equal("Primary station", active.Name);
            Assert.Equal("COM999", active.Hardware.PortName);
            Assert.Equal("XX0TEST", active.Operator?.Callsign);
            Assert.Equal("TESTVILLE", active.Operator?.Qth);
            Assert.Single(profiles.Profiles);
            Assert.True(profiles.Profiles[0].IsActive);
            Assert.True(File.Exists(Path.Combine(directory, "station-profiles.json")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task KeepsOperatorHardwareAndBandsIndependentForEachStation()
    {
        string directory = CreateDirectory();
        try
        {
            using AgentStationProfileStore store = CreateStore(directory);
            AgentStationProfilesResponse initial = await store.GetProfilesAsync();
            await store.UpdateOperatorAsync(new OperatorProfile("XX0TEST"));
            await store.UpdateHardwareAsync(settings => settings with
            {
                PortName = "COM999",
                AudioInputId = "synthetic-audio-a",
                AllowedTransmitBands = ["20 m"]
            });
            const string secondId = "station-x6100";
            await store.ApplyCatalogAsync(new ApplyAgentStationProfilesRequest(
                secondId,
                [
                    new AgentStationProfileDefinition(
                        initial.ActiveProfileId,
                        "Удалённая станция",
                        AgentStationProfileStore.Icom7100ModelId),
                    new AgentStationProfileDefinition(
                        secondId,
                        "Локальная станция",
                        AgentStationProfileStore.XieguX6100ModelId)
                ]));
            await store.UpdateOperatorAsync(new OperatorProfile("XX1TEST"));
            await store.UpdateHardwareAsync(settings => settings with
            {
                PortName = "COM998",
                AudioInputId = "synthetic-audio-b",
                AllowedTransmitBands = ["2 m"]
            });

            ActiveAgentStationProfile second = await store.GetActiveAsync();
            await store.ActivateAsync(initial.ActiveProfileId);
            ActiveAgentStationProfile first = await store.GetActiveAsync();

            Assert.Equal("XX1TEST", second.Operator?.Callsign);
            Assert.Equal("COM998", second.Hardware.PortName);
            Assert.Equal(["2 m"], second.Hardware.AllowedTransmitBands!);
            Assert.Equal(AgentStationProfileStore.XieguX6100ModelId, second.RadioModelId);
            Assert.Equal("XX0TEST", first.Operator?.Callsign);
            Assert.Equal("COM999", first.Hardware.PortName);
            Assert.Equal(["20 m"], first.Hardware.AllowedTransmitBands!);
            Assert.Equal(AgentStationProfileStore.Icom7100ModelId, first.RadioModelId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AppliedCatalogSurvivesReloadAndRejectsDuplicateNames()
    {
        string directory = CreateDirectory();
        try
        {
            string profilesPath = Path.Combine(directory, "station-profiles.json");
            string hardwarePath = Path.Combine(directory, "ic7100.json");
            string operatorPath = Path.Combine(directory, "operator.json");
            using (AgentStationProfileStore store = new(
                profilesPath,
                hardwarePath,
                operatorPath))
            {
                _ = await store.GetProfilesAsync();
                await store.ApplyCatalogAsync(new ApplyAgentStationProfilesRequest(
                    "local",
                    [
                        new AgentStationProfileDefinition(
                            "default",
                            "Удалённая",
                            AgentStationProfileStore.Icom7100ModelId),
                        new AgentStationProfileDefinition(
                            "local",
                            "Локальная",
                            AgentStationProfileStore.XieguX6100ModelId)
                    ]));
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    store.ApplyCatalogAsync(new ApplyAgentStationProfilesRequest(
                        "default",
                        [
                            new AgentStationProfileDefinition(
                                "default",
                                "Одинаковая",
                                AgentStationProfileStore.Icom7100ModelId),
                            new AgentStationProfileDefinition(
                                "local",
                                "одинаковая",
                                AgentStationProfileStore.XieguX6100ModelId)
                        ])));
            }

            using AgentStationProfileStore reloaded = new(
                profilesPath,
                hardwarePath,
                operatorPath);
            AgentStationProfilesResponse result = await reloaded.GetProfilesAsync();
            Assert.Equal("local", result.ActiveProfileId);
            Assert.Equal(2, result.Profiles.Count);
            Assert.Equal("Локальная", result.Profiles.Single(profile => profile.IsActive).Name);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LogbookIsSeparatedByStationProfile()
    {
        string directory = CreateDirectory();
        try
        {
            using AgentStationProfileStore stations = CreateStore(directory);
            AgentStationProfilesResponse initial = await stations.GetProfilesAsync();
            AgentStationLogbookStore logbook = new(stations, directory, TimeProvider.System);
            await logbook.AppendAsync(
                new QsoLogEntry(
                    DateTimeOffset.UnixEpoch,
                    "XX1TEST",
                    new RadioFrequency(14_060_000),
                    "599",
                    "599"),
                "XX0TEST");
            await stations.ApplyCatalogAsync(new ApplyAgentStationProfilesRequest(
                "second",
                [
                    new AgentStationProfileDefinition(
                        initial.ActiveProfileId,
                        "Первая",
                        AgentStationProfileStore.Icom7100ModelId),
                    new AgentStationProfileDefinition(
                        "second",
                        "Вторая",
                        AgentStationProfileStore.Icom7100ModelId)
                ]));

            Assert.Empty(await logbook.ReadAsync());
            await logbook.AppendAsync(
                new QsoLogEntry(
                    DateTimeOffset.UnixEpoch.AddMinutes(1),
                    "XX2TEST",
                    new RadioFrequency(14_061_000),
                    "579",
                    "579"),
                "XX3TEST");
            await stations.ActivateAsync(initial.ActiveProfileId);

            Assert.Single(await logbook.ReadAsync());
            Assert.True(File.Exists(Path.Combine(directory, "cwcopilot.adi")));
            Assert.True(File.Exists(Path.Combine(directory, "cwcopilot-second.adi")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static AgentStationProfileStore CreateStore(string directory) => new(
        Path.Combine(directory, "station-profiles.json"),
        Path.Combine(directory, "ic7100.json"),
        Path.Combine(directory, "operator.json"));

    private static string CreateDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-stations-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
