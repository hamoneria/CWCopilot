using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class ProfileBackupTests
{
    private const string Contact = "<ADIF_VER:5>3.1.4<EOH>\n<CALL:7>XX1TEST<QSO_DATE:8>20260101<TIME_ON:6>120000<FREQ:6>14.060<MODE:2>CW<RST_SENT:3>599<RST_RCVD:3>579<EOR>\n";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task MultipleStationConfigurationsKeepTheirOwnOperatorsJournalsAndActiveSelection()
    {
        using Fixture source = new();
        LaunchProfile original = await source.CreateStationAsync(false);
        string stationRoot = Path.Combine(source.Root, "stations", original.Id);
        string settings = Path.Combine(stationRoot, "settings");
        using AgentStationProfileStore profiles = new(Path.Combine(settings, "station-profiles.json"),
            Path.Combine(settings, "ic7100.json"), Path.Combine(settings, "operator.json"));
        AgentStationProfilesResponse created = await profiles.CreateAsync("Synthetic second radio", AgentStationProfileStore.XieguX6100ModelId);
        string secondId = created.Profiles.Single(static station => station.RadioModelId == AgentStationProfileStore.XieguX6100ModelId).Id;
        await profiles.ActivateAsync(secondId);
        await profiles.UpdateOperatorAsync(new("XX2TEST"));
        string secondContact = Contact.Replace("XX1TEST", "XX3TEST", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(stationRoot, "logbook", $"cwcopilot-{secondId}.adi"), secondContact);
        ProfileBackupArchive archive = await source.Service.CaptureAsync(original);
        Assert.Equal(2, archive.StationCount);
        Assert.Equal(2, archive.ContactCount);
        using Fixture target = new();
        LaunchProfile imported = await target.Service.ImportAsync(archive, target.Store, 0, 17431);
        string importedRoot = Path.Combine(target.Root, "stations", imported.Id);
        string importedSettings = Path.Combine(importedRoot, "settings");
        using AgentStationProfileStore restored = new(Path.Combine(importedSettings, "station-profiles.json"),
            Path.Combine(importedSettings, "ic7100.json"), Path.Combine(importedSettings, "operator.json"));
        ActiveAgentStationProfile active = await restored.GetActiveAsync();
        Assert.Equal("XX2TEST", active.Operator!.Callsign);
        Assert.NotEqual(secondId, active.Id);
        Assert.Equal(secondContact, await File.ReadAllTextAsync(Path.Combine(importedRoot, "logbook", $"cwcopilot-{active.Id}.adi")));
        AgentStationProfilesResponse all = await restored.GetProfilesAsync();
        string firstId = all.Profiles.Single(static station => station.Callsign == "XX0TEST").Id;
        Assert.Equal(Contact, await File.ReadAllTextAsync(Path.Combine(importedRoot, "logbook", $"cwcopilot-{firstId}.adi")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoundTripPreservesContactsAndSettingsWithNewIdentityAndNoAuthority(bool training)
    {
        using Fixture fixture = new();
        LaunchProfile original = await fixture.CreateStationAsync(training);
        ProfileBackupService service = fixture.Service;
        ProfileBackupArchive archive = await service.CaptureAsync(original);
        Assert.Equal(1, archive.ContactCount);
        Assert.Equal(1, archive.StationCount);
        Assert.True(archive.HasAutomation);
        Assert.True(archive.HasPreferences);
        string file = Path.Combine(fixture.Root, "private.cwprofile");
        await service.WriteAsync(archive, file);
        string content = await ReadPayloadAsync(file);
        Assert.DoesNotContain("PRIVATE_CREDENTIAL_REFERENCE", content, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_SERVER_ID", content, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_AUDIO_ID", content, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_SECRET", content, StringComparison.Ordinal);
        Assert.DoesNotContain(original.Id, content, StringComparison.Ordinal);

        using Fixture target = new();
        LaunchProfile existing = new() { Name = archive.Name, AccessMode = LaunchAccessMode.TrustedNetwork };
        LaunchProfileCatalog before = target.Store.Save(target.Store.Load() with { SelectedId = existing.Id, Profiles = [existing] });
        ProfileBackupArchive loaded = await target.Service.ReadAsync(file);
        LaunchProfile imported = await target.Service.ImportAsync(loaded, target.Store, before.Revision, 17431);
        Assert.NotEqual(original.Id, imported.Id);
        Assert.NotEqual(existing.Name, imported.Name);
        Assert.False(imported.AllowNetwork);
        Assert.Null(imported.LocalCredentialId);
        Assert.Null(imported.RoomCredentialId);
        Assert.Null(imported.MonitorCredentialId);
        Assert.Null(imported.BrowserHostName);
        Assert.Equal(existing.Id, target.Store.Load().SelectedId);
        Assert.Equal(2, target.Store.Load().Profiles.Length);
        string settings = Path.Combine(target.Root, training ? "training" : "stations", imported.Id, "settings");
        string newServer = await File.ReadAllTextAsync(Path.Combine(settings, "server-id.txt"));
        Assert.True(Guid.TryParseExact(newServer, "N", out _));
        Assert.NotEqual("PRIVATE_SERVER_ID", newServer);
        using AgentStationProfileStore profiles = new(Path.Combine(settings, "station-profiles.json"),
            Path.Combine(settings, "ic7100.json"), Path.Combine(settings, "operator.json"));
        ActiveAgentStationProfile station = await profiles.GetActiveAsync();
        Assert.NotEqual("default", station.Id);
        Assert.Equal("XX0TEST", station.Operator!.Callsign);
        Assert.Null(station.Hardware.PortName);
        Assert.Null(station.Hardware.AudioInputId);
        Assert.Equal(19200, station.Hardware.BaudRate);
        Assert.Equal(Contact, await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(settings)!, "logbook", $"cwcopilot-{station.Id}.adi")));
        Assert.False(Directory.Exists(Path.Combine(settings, "station-sessions")));
        Assert.False(File.Exists(Path.Combine(settings, "ai-provider.json")));
        Assert.False(File.Exists(Path.Combine(settings, "tx-safety.pending")));
        using JsonDocument automation = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(settings, "imported-automation", station.Id + ".json")));
        Assert.Equal(4, automation.RootElement.GetProperty("MaximumTotalTransmissions").GetInt32());
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"station|{newServer}|{station.Id}")))[..16].ToLowerInvariant();
        using DesktopOperatingPreferencesStore preferences = new(Path.Combine(target.Root, "preferences", $"operating-{key}.json"));
        Assert.Equal(23, (await preferences.LoadAsync()).WordsPerMinute);
        string client = Path.Combine(target.Root, "clients", imported.Id, "settings");
        Assert.Equal("de", (await new DesktopLanguageSettingsStore(Path.Combine(client, "language.json")).LoadAsync()).Language);
        using DesktopCwStylePreferencesStore style = new(Path.Combine(client, "cw-style.json"));
        Assert.Equal(24, (await style.LoadAsync())!.WordsPerMinute);
    }

    [Fact]
    public async Task RemoteBackupContainsOnlyClientSettingsEvenWhenLocalFoldersExist()
    {
        using Fixture fixture = new();
        LaunchProfile local = await fixture.CreateStationAsync(false);
        LaunchProfile client = local with
        {
            Role = LaunchRole.Client,
            ServerUrl = "http://station.example.invalid:17310",
            RustDeskCompatibilityRelay = true,
            MonitorOnly = true
        };
        ProfileBackupArchive archive = await fixture.Service.CaptureAsync(client);
        Assert.Equal(0, archive.ContactCount);
        Assert.Equal(0, archive.StationCount);
        Assert.False(archive.HasAutomation);
        using Fixture target = new();
        LaunchProfile imported = await target.Service.ImportAsync(archive, target.Store, 0, 17431);
        Assert.Equal(client.ServerUrl, imported.ServerUrl);
        Assert.True(imported.MonitorOnly);
        Assert.True(imported.RustDeskCompatibilityRelay);
        Assert.Null(imported.RoomCredentialId);
        Assert.False(Directory.Exists(Path.Combine(target.Root, "stations", imported.Id)));
        Assert.Empty(Directory.GetFiles(target.Root, "*.adi", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task StaleCatalogAndCancellationNeverPublishAnIncompleteProfile()
    {
        using Fixture fixture = new();
        ProfileBackupArchive archive = await fixture.Service.CaptureAsync(await fixture.CreateStationAsync(false));
        using Fixture target = new();
        target.Store.Save(target.Store.Load());
        await Assert.ThrowsAsync<InvalidOperationException>(() => target.Service.ImportAsync(archive, target.Store, 0, 17431));
        using CancellationTokenSource cancellation = new(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => target.Service.ImportAsync(archive, target.Store, 1, 17431, cancellation.Token));
        Assert.Empty(target.Store.Load().Profiles);
        Assert.False(Directory.Exists(Path.Combine(target.Root, "stations")));
        Assert.Empty(Directory.GetDirectories(target.Root, ".profile-import-*"));
    }

    [Fact]
    public async Task FailureAtCatalogCommitRollsBackNewFilesWithoutChangingOldProfile()
    {
        using Fixture fixture = new();
        ProfileBackupArchive archive = await fixture.Service.CaptureAsync(await fixture.CreateStationAsync(false));
        using Fixture target = new();
        target.Store.Save(target.Store.Load());
        using (FileStream held = new(Path.Combine(target.Root, "settings", "launch-profiles.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAsync<IOException>(() => target.Service.ImportAsync(archive, target.Store, 1, 17431));
        Assert.Empty(target.Store.Load().Profiles);
        Assert.Empty(Directory.GetDirectories(Path.Combine(target.Root, "stations")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(target.Root, "clients")));
        Assert.Empty(Directory.GetFiles(Path.Combine(target.Root, "preferences")));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("credential")]
    [InlineData("contacts")]
    [InlineData("automation")]
    [InlineData("unknown-entry")]
    [InlineData("oversize")]
    public async Task RejectsCorruptionUnknownFieldsExtraPathsAndUnboundedContent(string damage)
    {
        using Fixture fixture = new();
        ProfileBackupArchive archive = await fixture.Service.CaptureAsync(await fixture.CreateStationAsync(false));
        string file = Path.Combine(fixture.Root, "input.cwprofile");
        await fixture.Service.WriteAsync(archive, file);
        JsonNode node = JsonNode.Parse(await ReadPayloadAsync(file))!;
        if (damage == "version") node["version"] = 999;
        if (damage == "credential") node["launch"]!["localCredentialId"] = "PRIVATE_SECRET";
        if (damage == "contacts") node["stations"]![0]!["contactCount"] = 999;
        if (damage == "automation") node["stations"]![0]!["automation"]!["maximumTotalTransmissions"] = 999;
        using (FileStream output = File.Create(file))
        using (ZipArchive zip = new(output, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = zip.CreateEntry("profile.json");
            using (Stream stream = entry.Open())
            {
                if (damage == "oversize")
                {
                    byte[] zeros = new byte[1024 * 1024];
                    for (int i = 0; i < 65; i++) stream.Write(zeros);
                }
                else using (StreamWriter writer = new(stream)) writer.Write(node.ToJsonString());
            }
            if (damage == "unknown-entry") zip.CreateEntry("../escape.json");
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.ReadAsync(file));
        Assert.Single(fixture.Store.Load().Profiles);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "escape.json")));
    }

    private static async Task<string> ReadPayloadAsync(string path)
    {
        using ZipArchive zip = ZipFile.OpenRead(path);
        using StreamReader reader = new(zip.GetEntry("profile.json")!.Open());
        return await reader.ReadToEndAsync();
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "cw-profile-backup-" + Guid.NewGuid().ToString("N"));
        public LaunchProfileStore Store => new(Path.Combine(Root, "settings"));
        public ProfileBackupService Service => new(Root, StationSessionStore.ValidateAutomation);
        public Fixture() => Directory.CreateDirectory(Root);

        public async Task<LaunchProfile> CreateStationAsync(bool training)
        {
            LaunchProfile profile = new()
            {
                Name = "Synthetic station",
                Training = training,
                HostsTrainingRoom = training,
                Role = LaunchRole.Server,
                AllowNetwork = true,
                RoomCredentialId = "PRIVATE_CREDENTIAL_REFERENCE",
                LocalCredentialId = "PRIVATE_CREDENTIAL_REFERENCE",
                AccessMode = LaunchAccessMode.Password
            };
            Store.Save(Store.Load() with { SelectedId = profile.Id, Profiles = [profile] });
            string stationRoot = Path.Combine(Root, training ? "training" : "stations", profile.Id);
            string settings = Path.Combine(stationRoot, "settings");
            Directory.CreateDirectory(settings);
            await new OperatorProfileStore(Path.Combine(settings, "operator.json")).SaveAsync(new("XX0TEST", "TEST", "TEST QTH", "AA00"));
            await new Icom7100SettingsStore(Path.Combine(settings, "ic7100.json")).SaveAsync(new(AudioInputId: "PRIVATE_AUDIO_ID",
                AllowedTransmitBands: ["20 m"]));
            using AgentStationProfileStore stations = new(Path.Combine(settings, "station-profiles.json"),
                Path.Combine(settings, "ic7100.json"), Path.Combine(settings, "operator.json"));
            await stations.GetActiveAsync();
            await File.WriteAllTextAsync(Path.Combine(settings, "server-id.txt"), "PRIVATE_SERVER_ID");
            await File.WriteAllTextAsync(Path.Combine(settings, "ai-provider.json"), "PRIVATE_SECRET");
            await File.WriteAllTextAsync(Path.Combine(settings, "tx-safety.pending"), "PRIVATE_SECRET");
            Directory.CreateDirectory(Path.Combine(stationRoot, "logbook"));
            await File.WriteAllTextAsync(Path.Combine(stationRoot, "logbook", "cwcopilot.adi"), Contact);
            string sessions = Path.Combine(settings, "station-sessions"); Directory.CreateDirectory(sessions);
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("default")));
            await File.WriteAllTextAsync(Path.Combine(sessions, hash + ".json"), JsonSerializer.Serialize(new
            {
                version = 1,
                snapshot = new { stationProfileId = "default", runState = "Running", transmitText = "PRIVATE_SECRET" },
                automation = new StationAutomationSettings(14_060_000, MaximumTotalTransmissions: 4, InitiateCq: true)
            }, JsonOptions));
            string preferenceKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("station|PRIVATE_SERVER_ID|default")))[..16].ToLowerInvariant();
            using DesktopOperatingPreferencesStore preferences = new(Path.Combine(Root, "preferences", $"operating-{preferenceKey}.json"));
            await preferences.SaveAsync(new() { WordsPerMinute = 23 });
            string client = Path.Combine(Root, "clients", profile.Id, "settings");
            await new DesktopLanguageSettingsStore(Path.Combine(client, "language.json")).SaveAsync(new("de"));
            using DesktopCwStylePreferencesStore style = new(Path.Combine(Root, "settings", "cw-style.json"));
            await style.SaveAsync(new(24, true));
            return profile;
        }

        public void Dispose() => Directory.Delete(Root, true);
    }
}
