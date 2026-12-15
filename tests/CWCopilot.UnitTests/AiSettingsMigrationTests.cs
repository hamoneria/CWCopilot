using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class AiSettingsMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cwcopilot-ai-migration-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ImportsSameProfileWithoutDeletingOriginalOrOverwritingNewSettings()
    {
        string legacy = Path.Combine(_root, "client", "ai.json");
        string targetDirectory = Path.Combine(_root, "station", "settings");
        AiProviderSettings original = new(Enabled: true, PreviewEnabled: true, MaximumHistoryTurns: 9,
            CredentialId: "provider.offline-deterministic");
        await new AiProviderSettingsStore(legacy).SaveAsync(original);
        await AiSettingsMigration.ImportIfMissingAsync(legacy, targetDirectory);
        AiProviderSettingsStore target = new(Path.Combine(targetDirectory, "ai-provider.json"));
        Assert.Equal(original, await target.LoadAsync());
        Assert.Equal(original, await new AiProviderSettingsStore(legacy).LoadAsync());
        AiProviderSettings updated = original with { MaximumHistoryTurns = 12 };
        await target.SaveAsync(updated);
        await AiSettingsMigration.ImportIfMissingAsync(legacy, targetDirectory);
        Assert.Equal(updated, await target.LoadAsync());
    }

    [Fact]
    public async Task CorruptLegacyDoesNotBlockStationAndNoticeClearsOnlyAfterExplicitSave()
    {
        Directory.CreateDirectory(_root);
        string legacy = Path.Combine(_root, "ai.json");
        await File.WriteAllTextAsync(legacy, "{broken");
        CWCopilotDataPaths paths = new(Path.Combine(_root, "station"), _root, true);
        await AiSettingsMigration.ImportIfMissingAsync(legacy, paths.MachineSettingsDirectory);
        using AgentAiSettingsService service = new(paths, new NoCredentials());
        AgentAiSettingsResponse response = await service.ReadAsync(CancellationToken.None);
        Assert.Equal("legacy_ai_import_failed", response.MigrationNotice);
        Assert.False(response.Settings.Enabled);
        AgentAiSettingsResponse saved = await service.SaveAsync(new(response.Settings, response.Revision), CancellationToken.None);
        Assert.Null(saved.MigrationNotice);
        Assert.Equal("{broken", await File.ReadAllTextAsync(legacy));
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private sealed class NoCredentials : IAiCredentialStore
    {
        public bool Exists(string credentialId) => false;
        public string? Read(string credentialId) => null;
        public void Save(string credentialId, string secret) => throw new InvalidOperationException("Не должен изменять ключи.");
        public void Delete(string credentialId) => throw new InvalidOperationException("Не должен изменять ключи.");
    }
}
