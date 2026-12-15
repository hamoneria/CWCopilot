using CWCopilot.Desktop;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class DesktopStationPreferenceIdentityTests
{
    [Fact]
    public async Task ImportedCwStyleIsUsedWithoutOverwritingOtherStations()
    {
        string directory = Directory.CreateTempSubdirectory("cw-style-").FullName;
        try
        {
            string client = Path.Combine(directory, "client");
            string shared = Path.Combine(directory, "shared");
            string localStyle = DesktopCwStylePreferencesStore.ResolveFilePath(client, null);
            string sharedStyle = DesktopCwStylePreferencesStore.ResolveFilePath(client, shared);
            using DesktopCwStylePreferencesStore original = new(sharedStyle);
            await original.SaveAsync(new(18));
            using DesktopCwStylePreferencesStore imported = new(localStyle);
            await imported.SaveAsync(new(25));

            Assert.Equal(localStyle, DesktopCwStylePreferencesStore.ResolveFilePath(client, shared));
            Assert.Equal(sharedStyle, DesktopCwStylePreferencesStore.ResolveFilePath(Path.Combine(directory, "other"), shared));
            Assert.Equal(18, (await original.LoadAsync())!.WordsPerMinute);
            Assert.Equal(25, (await imported.LoadAsync())!.WordsPerMinute);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void StationProfileKeepsKeyIndependentOfTransport()
    {
        string first = DesktopStationPreferenceIdentity.BuildKey("station-one");
        string second = DesktopStationPreferenceIdentity.BuildKey("station-one");

        Assert.Equal(first, second);
        Assert.Equal(16, first.Length);
    }

    [Fact]
    public void DifferentStationProfilesDoNotSharePreferences()
    {
        Assert.NotEqual(
            DesktopStationPreferenceIdentity.BuildKey("station-one"),
            DesktopStationPreferenceIdentity.BuildKey("station-two"));
    }

    [Fact]
    public async Task MigratesMostRecentLegacyRelayPreferencesOnlyOnce()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-relay-preferences-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string older = Path.Combine(directory, "operating-1111111111111111.json");
            string newer = Path.Combine(directory, "operating-2222222222222222.json");
            string destination = Path.Combine(directory, "operating-3333333333333333.json");
            await File.WriteAllTextAsync(older, "older");
            await File.WriteAllTextAsync(newer, "newer");
            File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddMinutes(-2));
            File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddMinutes(-1));

            DesktopStationPreferenceIdentity.TryMigrateLegacyEndpointPreferences(
                directory,
                destination);

            Assert.Equal("newer", await File.ReadAllTextAsync(destination));

            await File.WriteAllTextAsync(newer, "changed");
            DesktopStationPreferenceIdentity.TryMigrateLegacyEndpointPreferences(
                directory,
                destination);
            Assert.Equal("newer", await File.ReadAllTextAsync(destination));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
