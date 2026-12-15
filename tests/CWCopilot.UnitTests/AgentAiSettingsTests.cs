using System.Text.Json;
using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class AgentAiSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cwcopilot-ai-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ServerSettingsSurviveReloadButNeverReturnTheCredential()
    {
        MemoryCredentials keys = new();
        CWCopilotDataPaths paths = new(_root, _root, true);
        using AgentAiSettingsService service = new(paths, keys);
        AgentAiSettingsResponse initial = await service.ReadAsync(CancellationToken.None);
        AgentAiSettingsResponse saved = await service.SaveAsync(new(initial.Settings with
        { Enabled = true, PreviewEnabled = true, MaximumHistoryTurns = 9 }, initial.Revision, "synthetic-secret"), CancellationToken.None);
        Assert.True(saved.HasCredential);
        Assert.NotEqual(initial.Revision, saved.Revision);
        Assert.DoesNotContain("synthetic-secret", JsonSerializer.Serialize(saved), StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-secret", await File.ReadAllTextAsync(Path.Combine(paths.MachineSettingsDirectory, "ai-provider.json")), StringComparison.Ordinal);
        using AgentAiSettingsService reloaded = new(paths, keys);
        AgentAiSettingsResponse recovered = await reloaded.ReadAsync(CancellationToken.None);
        Assert.Equal(saved.Settings, recovered.Settings);
        Assert.True(recovered.HasCredential);
    }

    [Fact]
    public async Task ConcurrentEditIsRejectedBeforeItCanReplaceTheKey()
    {
        MemoryCredentials keys = new();
        using AgentAiSettingsService service = new(new(_root, _root, true), keys);
        AgentAiSettingsResponse initial = await service.ReadAsync(CancellationToken.None);
        await service.SaveAsync(new(initial.Settings, initial.Revision, "synthetic-first"), CancellationToken.None);
        await Assert.ThrowsAsync<StationSessionConflictException>(() => service.SaveAsync(
            new(initial.Settings, initial.Revision, "synthetic-stale"), CancellationToken.None));
        Assert.Equal("synthetic-first", keys.Read("provider.offline-deterministic"));
    }

    [Fact]
    public async Task RejectedSettingsAndFailedDiskWriteDoNotEraseThePreviousKey()
    {
        MemoryCredentials keys = new();
        keys.Save("provider.offline-deterministic", "synthetic-existing");
        CWCopilotDataPaths paths = new(_root, _root, true);
        using AgentAiSettingsService service = new(paths, keys);
        AgentAiSettingsResponse initial = await service.ReadAsync(CancellationToken.None);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(
            new(initial.Settings with { MaximumHistoryTurns = 99 }, initial.Revision, DeleteCredential: true), CancellationToken.None));
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(paths.MachineSettingsDirectory, "synthetic obstruction");
        await Assert.ThrowsAnyAsync<IOException>(() => service.SaveAsync(
            new(initial.Settings, initial.Revision, "synthetic-new"), CancellationToken.None));
        Assert.Equal("synthetic-existing", keys.Read("provider.offline-deterministic"));
    }

    [Fact]
    public async Task TestUsesSyntheticOfflineConversationAndDoesNotSaveOrDeleteSettings()
    {
        MemoryCredentials keys = new();
        using AgentAiSettingsService service = new(new(_root, _root, true), keys);
        AgentAiSettingsResponse initial = await service.ReadAsync(CancellationToken.None);
        AgentAiTestResponse result = await service.TestAsync(new(initial.Settings), CancellationToken.None);
        Assert.True(result.ReplyCharacters > 0);
        Assert.Equal(initial, await service.ReadAsync(CancellationToken.None));
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public async Task DeleteKeyRequiresCurrentRevisionAndDoesNotRevealIt()
    {
        MemoryCredentials keys = new();
        using AgentAiSettingsService service = new(new(_root, _root, true), keys);
        AgentAiSettingsResponse initial = await service.ReadAsync(CancellationToken.None);
        AgentAiSettingsResponse saved = await service.SaveAsync(new(initial.Settings, initial.Revision, "synthetic-key"), CancellationToken.None);
        AgentAiSettingsResponse deleted = await service.SaveAsync(new(saved.Settings, saved.Revision, DeleteCredential: true), CancellationToken.None);
        Assert.False(deleted.HasCredential);
        Assert.Null(keys.Read("provider.offline-deterministic"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        GC.SuppressFinalize(this);
    }

    private sealed class MemoryCredentials : IAiCredentialStore
    {
        private readonly Dictionary<string, string> _values = [];
        public void Save(string credentialId, string secret) => _values[credentialId] = secret;
        public string? Read(string credentialId) => _values.GetValueOrDefault(credentialId);
        public bool Exists(string credentialId) => _values.ContainsKey(credentialId);
        public void Delete(string credentialId) => _values.Remove(credentialId);
    }
}
