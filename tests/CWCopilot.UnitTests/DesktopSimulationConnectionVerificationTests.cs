using CWCopilot.Desktop;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class DesktopSimulationConnectionVerificationTests
{
    [Theory]
    [InlineData(
        DesktopConnectionMode.SimulationLocal,
        DesktopConnectionMode.Local,
        "http://127.0.0.1:7330",
        false)]
    [InlineData(
        DesktopConnectionMode.SimulationRemote,
        DesktopConnectionMode.Remote,
        "http://192.0.2.63:7330",
        true)]
    public void LegacySimulationModesBecomeOrdinaryAgentConnectionsThatRequireReview(
        DesktopConnectionMode legacyMode,
        DesktopConnectionMode expectedMode,
        string url,
        bool expectedRemote)
    {
        DesktopConnectionSettings validated =
            DesktopConnectionSettingsStore.Validate(new DesktopConnectionSettings(
                Mode: legacyMode,
                AgentUrl: url));

        Assert.Equal(expectedMode, validated.Mode);
        Assert.Equal(url, validated.AgentUrl);
        Assert.Equal(expectedRemote, validated.Mode == DesktopConnectionMode.Remote);
        Assert.True(validated.RequiresAgentReconfiguration);
        Assert.All(
            validated.StationProfiles!,
            static profile => Assert.True(profile.RequiresAgentReconfiguration));
    }

    [Fact]
    public async Task LoadingLegacySimulationPersistsMigrationMarkerAndNormalMode()
    {
        string directory = CreateDirectory();
        try
        {
            string path = Path.Combine(directory, "desktop-connection.json");
            await File.WriteAllTextAsync(
                path,
                """
                {
                  "Mode": "SimulationLocal",
                  "AgentUrl": "http://127.0.0.1:7330",
                  "StationProfileId": "default",
                  "StationProfileName": "Synthetic virtual node"
                }
                """);
            DesktopConnectionSettingsStore store = new(path);

            DesktopConnectionSettings loaded = await store.LoadAsync();
            string persisted = await File.ReadAllTextAsync(path);

            Assert.Equal(DesktopConnectionMode.Local, loaded.Mode);
            Assert.True(loaded.RequiresAgentReconfiguration);
            Assert.Contains("\"Mode\": \"Local\"", persisted, StringComparison.Ordinal);
            Assert.Contains(
                "\"RequiresAgentReconfiguration\": true",
                persisted,
                StringComparison.Ordinal);
            Assert.DoesNotContain("SimulationLocal", persisted, StringComparison.Ordinal);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task DesktopRefusesLegacySimulationProfileUntilAgentIsReconfigured()
    {
        using EnvironmentVariableScope environment = new();
        EnvironmentVariableScope.ClearDesktopAgentUrl();
        string directory = CreateDirectory();
        try
        {
            DesktopConnectionSettingsStore store = new(
                Path.Combine(
                    directory,
                    "local",
                    "settings",
                    "desktop-connection.json"));
            await store.SaveAsync(new DesktopConnectionSettings(
                Mode: DesktopConnectionMode.Local,
                AgentUrl: "http://127.0.0.1:7330",
                RequiresAgentReconfiguration: true,
                StationProfiles:
                [
                    new DesktopStationProfile(
                        "default",
                        "Synthetic virtual node",
                        DesktopConnectionMode.Local,
                        "http://127.0.0.1:7330",
                        RequiresAgentReconfiguration: true)
                ]));

            await Assert.ThrowsAsync<DesktopConnectionRequiredException>(
                () => DesktopStartupConfiguration.LoadAsync(
                    directory,
                    new EmptySecretStore()));
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public void NewConnectionModesRemainOrdinaryLocalOrRemoteAgentNodes()
    {
        DesktopConnectionSettings local =
            DesktopConnectionSettingsStore.Validate(new DesktopConnectionSettings());
        DesktopConnectionSettings remote =
            DesktopConnectionSettingsStore.Validate(new DesktopConnectionSettings(
                Mode: DesktopConnectionMode.Remote,
                AgentUrl: "http://192.0.2.62:7310",
                TrustedNetworkMode: true));

        Assert.Equal(DesktopConnectionMode.Local, local.Mode);
        Assert.False(local.RequiresAgentReconfiguration);
        Assert.Equal(DesktopConnectionMode.Remote, remote.Mode);
        Assert.False(remote.RequiresAgentReconfiguration);
    }

    private static string CreateDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-simulation-migration-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void DeleteDirectory(string directory)
    {
        string resolved = Path.GetFullPath(directory);
        string expectedRoot = Path.GetFullPath(Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-simulation-migration-tests"));
        if (!resolved.StartsWith(
                expectedRoot + Path.DirectorySeparatorChar,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Synthetic verification directory escaped its root.");
        }

        if (Directory.Exists(resolved))
        {
            Directory.Delete(resolved, recursive: true);
        }
    }

    private sealed class EmptySecretStore : ISecretStore
    {
        public void Save(string credentialId, string value) =>
            throw new NotSupportedException();

        public string? Read(string credentialId) => null;

        public bool Exists(string credentialId) => false;

        public void Delete(string credentialId) =>
            throw new NotSupportedException();
    }

    private sealed class EnvironmentVariableScope : IDisposable
    {
        private const string AgentUrl = "CWCopilot__Desktop__AgentUrl";
        private readonly string? _agentUrl =
            Environment.GetEnvironmentVariable(AgentUrl);

        public static void ClearDesktopAgentUrl() =>
            Environment.SetEnvironmentVariable(AgentUrl, null);

        public void Dispose() =>
            Environment.SetEnvironmentVariable(AgentUrl, _agentUrl);
    }
}
