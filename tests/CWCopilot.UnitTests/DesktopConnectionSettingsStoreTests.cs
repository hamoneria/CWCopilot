using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class DesktopConnectionSettingsStoreTests
{
    [Fact]
    public async Task DefaultsToLocalLoopbackWithoutCredential()
    {
        string directory = CreateDirectory();
        try
        {
            DesktopConnectionSettingsStore store = new(
                Path.Combine(directory, "desktop-connection.json"));

            DesktopConnectionSettings settings = await store.LoadAsync();

            Assert.Equal(DesktopConnectionMode.Local, settings.Mode);
            Assert.Equal("http://127.0.0.1:7310", settings.AgentUrl);
            Assert.Null(settings.CredentialId);
            DesktopStationProfile profile = Assert.Single(settings.StationProfiles!);
            Assert.Equal("default", profile.Id);
            Assert.Equal("Primary node", profile.Name);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task StoresOnlyRemoteCredentialReference()
    {
        string directory = CreateDirectory();
        string path = Path.Combine(directory, "desktop-connection.json");
        try
        {
            DesktopConnectionSettingsStore store = new(path);
            await store.SaveAsync(new DesktopConnectionSettings(
                DesktopConnectionMode.Remote,
                "http://192.0.2.20:7310",
                RustDeskCompatibilityRelay: false,
                CredentialId: "agent-access"));

            DesktopConnectionSettings loaded = await store.LoadAsync();
            string json = await File.ReadAllTextAsync(path);

            Assert.Equal(DesktopConnectionMode.Remote, loaded.Mode);
            Assert.Equal("agent-access", loaded.CredentialId);
            Assert.DoesNotContain("token", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public void RejectsRemoteModeWithoutCredentialReference()
    {
        Assert.Throws<InvalidDataException>(() =>
            DesktopConnectionSettingsStore.Validate(new DesktopConnectionSettings(
                DesktopConnectionMode.Remote,
                "http://192.0.2.20:7310")));
    }

    [Fact]
    public async Task StoresMultipleStationsAndSelectsActiveProfile()
    {
        string directory = CreateDirectory();
        try
        {
            DesktopConnectionSettingsStore store = new(
                Path.Combine(directory, "desktop-connection.json"));
            DesktopStationProfile local = new(
                "local-radio",
                "Локальное радио");
            DesktopStationProfile remote = new(
                "remote-radio",
                "Удалённое радио",
                DesktopConnectionMode.Remote,
                "http://192.0.2.20:7310",
                CredentialId: "agent-access-remote-radio");

            await store.SaveAsync(new DesktopConnectionSettings(
                StationProfileId: remote.Id,
                StationProfileName: remote.Name,
                StationProfiles: [local, remote]));
            DesktopConnectionSettings loaded = await store.LoadAsync();

            Assert.Equal("remote-radio", loaded.StationProfileId);
            Assert.Equal("Удалённое радио", loaded.StationProfileName);
            Assert.Equal(DesktopConnectionMode.Remote, loaded.Mode);
            Assert.Equal("http://192.0.2.20:7310", loaded.AgentUrl);
            Assert.Equal(2, loaded.StationProfiles!.Count);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public void RejectsDuplicateStationNamesAndUnknownSelection()
    {
        DesktopStationProfile first = new("one", "Станция");
        DesktopStationProfile second = new("two", "станция");
        Assert.Throws<InvalidDataException>(() =>
            DesktopConnectionSettingsStore.Validate(new DesktopConnectionSettings(
                StationProfileId: "one",
                StationProfiles: [first, second])));
        Assert.Throws<InvalidDataException>(() =>
            DesktopConnectionSettingsStore.Validate(new DesktopConnectionSettings(
                StationProfileId: "missing",
                StationProfiles: [first])));
    }

    private static string CreateDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-connection-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void DeleteDirectory(string directory)
    {
        string resolved = Path.GetFullPath(directory);
        string expectedRoot = Path.GetFullPath(
            Path.Combine(Path.GetTempPath(), "cwcopilot-connection-tests"));
        if (!resolved.StartsWith(expectedRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Synthetic test directory escaped its root.");
        }

        if (Directory.Exists(resolved))
        {
            Directory.Delete(resolved, recursive: true);
        }
    }
}
