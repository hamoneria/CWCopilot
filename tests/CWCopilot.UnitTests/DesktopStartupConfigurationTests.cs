using CWCopilot.Desktop;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class DesktopStartupConfigurationTests
{
    [Fact]
    public void DefaultsToLoopbackLocalAgent()
    {
        using EnvironmentScope scope = new();
        scope.Clear();

        DesktopStartupConfiguration configuration =
            DesktopStartupConfiguration.FromEnvironment();

        Assert.Equal(new Uri("http://127.0.0.1:7310/"), configuration.AgentUri);
        Assert.False(configuration.RemoteAgent);
        Assert.Null(configuration.AccessToken);
    }

    [Fact]
    public void InfersRemoteModeAndKeepsTokenOutOfUri()
    {
        using EnvironmentScope scope = new();
        scope.Set("CWCopilot__Desktop__AgentUrl", "http://192.0.2.10:7310");
        scope.Set("CWCopilot__Desktop__AgentAccessToken", new string('x', 32));
        scope.Set("CWCopilot__Desktop__RemoteAgent", null);

        DesktopStartupConfiguration configuration =
            DesktopStartupConfiguration.FromEnvironment();

        Assert.True(configuration.RemoteAgent);
        Assert.Equal("192.0.2.10", configuration.AgentUri.Host);
        Assert.Equal(new string('x', 32), configuration.AccessToken);
        Assert.Empty(configuration.AgentUri.UserInfo);
    }

    [Fact]
    public void RejectsAgentUrlWithCredentialsOrPath()
    {
        using EnvironmentScope scope = new();
        scope.Set("CWCopilot__Desktop__AgentUrl", "http://user@example.invalid/private");

        Assert.Throws<InvalidOperationException>(
            DesktopStartupConfiguration.FromEnvironment);
    }

    [Fact]
    public async Task LoadsRemoteAddressAndCredentialFromPrivateStores()
    {
        using EnvironmentScope scope = new();
        scope.Clear();
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-startup-tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            DesktopConnectionSettingsStore store = new(
                Path.Combine(directory, "local", "settings", "desktop-connection.json"));
            await store.SaveAsync(new DesktopConnectionSettings(
                DesktopConnectionMode.Remote,
                "http://192.0.2.30:7310",
                RustDeskCompatibilityRelay: true,
                DesktopStartupConfiguration.RemoteCredentialId));
            FakeSecretStore secrets = new(new string('z', 32));

            DesktopStartupConfiguration configuration =
                await DesktopStartupConfiguration.LoadAsync(directory, secrets);

            Assert.True(configuration.RemoteAgent);
            Assert.True(configuration.RustDeskCompatibilityRelay);
            Assert.Equal("192.0.2.30", configuration.AgentUri.Host);
            Assert.Equal(new string('z', 32), configuration.AccessToken);
            Assert.Equal("default", configuration.StationProfileId);
            Assert.Equal("Primary node", configuration.StationProfileName);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void ExplicitStationProfileSurvivesTransportReplacement()
    {
        DesktopStartupConfiguration configuration = new(
            new Uri("http://127.0.0.1:49152"),
            AccessToken: null,
            RemoteAgent: true,
            StationProfileId: "station-one");

        DesktopStartupConfiguration replaced = configuration with
        {
            AgentUri = new Uri("http://192.0.2.10:7310")
        };

        Assert.Equal("station-one", replaced.StationProfileId);
    }

    [Fact]
    public async Task LoadsTrustedRemoteConnectionWithoutCredential()
    {
        using EnvironmentScope scope = new();
        scope.Clear();
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-startup-tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            DesktopConnectionSettingsStore store = new(
                Path.Combine(directory, "local", "settings", "desktop-connection.json"));
            await store.SaveAsync(new DesktopConnectionSettings(
                Mode: DesktopConnectionMode.Remote,
                AgentUrl: "http://192.0.2.40:7310",
                TrustedNetworkMode: true));

            DesktopStartupConfiguration configuration =
                await DesktopStartupConfiguration.LoadAsync(
                    directory,
                    new FakeSecretStore("unused"));

            Assert.True(configuration.RemoteAgent);
            Assert.Equal("192.0.2.40", configuration.AgentUri.Host);
            Assert.Null(configuration.AccessToken);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MigratesLegacyLauncherSettingsIntoNativeDesktopStoresOnce()
    {
        using EnvironmentScope scope = new();
        scope.Clear();
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-startup-tests",
            Guid.NewGuid().ToString("N"));
        string settingsDirectory = Path.Combine(directory, "local", "settings");
        try
        {
            Directory.CreateDirectory(settingsDirectory);
            string legacySettingsPath = Path.Combine(
                settingsDirectory,
                "remote-desktop.json");
            string legacyTokenPath = Path.Combine(
                settingsDirectory,
                "remote-desktop-token.txt");
            await File.WriteAllTextAsync(
                legacySettingsPath,
                "{\"AgentUrl\":\"http://127.0.0.1:7310\"}");
            await File.WriteAllTextAsync(legacyTokenPath, "synthetic-protected-value");
            RecordingSecretStore secrets = new();
            string expectedToken = new('m', 43);

            bool migrated = await LegacyDesktopConnectionMigrator.TryMigrateAsync(
                directory,
                Path.Combine(settingsDirectory, "desktop-connection.json"),
                secrets,
                decryptToken: value =>
                {
                    Assert.Equal("synthetic-protected-value", value);
                    return expectedToken;
                });
            DesktopStartupConfiguration configuration =
                await DesktopStartupConfiguration.LoadAsync(directory, secrets);

            Assert.True(migrated);
            Assert.True(configuration.RemoteAgent);
            Assert.True(configuration.RustDeskCompatibilityRelay);
            Assert.Equal(new Uri("http://127.0.0.1:7310/"), configuration.AgentUri);
            Assert.Equal(expectedToken, configuration.AccessToken);
            Assert.Equal(expectedToken, secrets.Read(
                DesktopStartupConfiguration.RemoteCredentialId));
            Assert.True(File.Exists(legacySettingsPath));
            Assert.True(File.Exists(legacyTokenPath));
            string nativeJson = await File.ReadAllTextAsync(
                Path.Combine(settingsDirectory, "desktop-connection.json"));
            Assert.DoesNotContain(expectedToken, nativeJson, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LoadsNativeRemoteSettingsDirectlyFromSiblingLegacyProduct()
    {
        using EnvironmentScope scope = new();
        scope.Clear();
        string root = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-startup-tests",
            Guid.NewGuid().ToString("N"));
        string product = Path.Combine(root, "CWCopilot-Product-win-x64");
        string legacy = Path.Combine(root, "CWCopilot-Desktop-win-x64");
        try
        {
            DesktopConnectionSettingsStore legacyStore = new(
                Path.Combine(legacy, "local", "settings", "desktop-connection.json"));
            await legacyStore.SaveAsync(new DesktopConnectionSettings(
                DesktopConnectionMode.Remote,
                "http://192.0.2.50:7310",
                RustDeskCompatibilityRelay: true,
                DesktopStartupConfiguration.RemoteCredentialId));
            RecordingSecretStore secrets = new();
            secrets.Save(DesktopStartupConfiguration.RemoteCredentialId, new string('r', 43));

            DesktopStartupConfiguration configuration =
                await DesktopStartupConfiguration.LoadAsync(
                    product + Path.DirectorySeparatorChar,
                    secrets);

            Assert.True(configuration.RemoteAgent);
            Assert.True(configuration.RustDeskCompatibilityRelay);
            Assert.Equal("192.0.2.50", configuration.AgentUri.Host);
            Assert.True(File.Exists(Path.Combine(
                product,
                "local",
                "settings",
                "desktop-connection.json")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private static readonly string[] Names =
        [
            "CWCopilot__Desktop__AgentUrl",
            "CWCopilot__Desktop__AgentAccessToken",
            "CWCopilot__Desktop__RemoteAgent",
            "CWCopilot__Desktop__StationProfileId"
        ];
        private readonly Dictionary<string, string?> _original = Names.ToDictionary(
            static name => name,
            Environment.GetEnvironmentVariable);

        public void Clear()
        {
            foreach (string name in Names)
            {
                Set(name, null);
            }
        }

        public void Set(string name, string? value)
        {
            if (!_original.ContainsKey(name))
            {
                throw new ArgumentOutOfRangeException(nameof(name));
            }

            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose()
        {
            foreach ((string name, string? value) in _original)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    private sealed class FakeSecretStore(string secret) : ISecretStore
    {
        public void Save(string credentialId, string value) =>
            throw new NotSupportedException();

        public string? Read(string credentialId) => secret;

        public bool Exists(string credentialId) => true;

        public void Delete(string credentialId) => throw new NotSupportedException();
    }

    private sealed class RecordingSecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _values = [];

        public void Save(string credentialId, string value) => _values[credentialId] = value;

        public string? Read(string credentialId) => _values.GetValueOrDefault(credentialId);

        public bool Exists(string credentialId) => _values.ContainsKey(credentialId);

        public void Delete(string credentialId) => _values.Remove(credentialId);
    }
}

[CollectionDefinition("Desktop startup environment", DisableParallelization = true)]
public sealed class DesktopStartupEnvironmentFixture;
