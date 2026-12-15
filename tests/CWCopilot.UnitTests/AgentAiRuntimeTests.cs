using CWCopilot.Agent;
using CWCopilot.AI;
using CWCopilot.Contracts;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class AgentAiRuntimeTests
{
    [Fact]
    public async Task RuntimeCapturesProviderKeyAndPrivacySettingsBeforeConcurrentSave()
    {
        string root = Path.Combine(Path.GetTempPath(), "cw-ai-runtime-" + Guid.NewGuid().ToString("N"));
        try
        {
            CWCopilotDataPaths paths = new(root, root, true);
            using BlockingCredentials credentials = new();
            credentials.Save("provider.openai", "synthetic-first-key");
            AiProviderSettingsStore store = new(Path.Combine(paths.MachineSettingsDirectory, "ai-provider.json"));
            await store.SaveAsync(new()
            {
                Enabled = true,
                PreviewEnabled = true,
                ProviderId = "openai",
                Model = "synthetic-model",
                CredentialId = "provider.openai",
                ShareName = false,
                MaximumHistoryTurns = 2,
                MaximumRequestsPerSession = 4
            });
            using AgentAiSettingsService service = new(paths, credentials);
            AgentAiSettingsResponse original = await service.ReadAsync(CancellationToken.None);
            Task<AgentAiRuntimeSettings> loading =
                Task.Run(() => service.CreateRuntimeAsync(CancellationToken.None));
            await credentials.ReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task<AgentAiSettingsResponse> saving = service.SaveAsync(new(original.Settings with
            {
                ShareName = true,
                MaximumHistoryTurns = 6,
                MaximumRequestsPerSession = 8
            }, original.Revision, "synthetic-second-key"), CancellationToken.None);
            Assert.False(saving.IsCompleted);
            credentials.AllowRead.Set();
            var first = await loading;
            using (first.Provider)
            {
                Assert.False(first.Disclosure.ShareName);
                Assert.Equal(2, first.MaximumHistoryTurns);
                Assert.Equal(4, first.Policy.MaximumRequestsPerSession);
                await saving;
                var second = await service.CreateRuntimeAsync(CancellationToken.None);
                using (second.Provider)
                {
                    Assert.True(second.Disclosure.ShareName);
                    Assert.Equal(6, second.MaximumHistoryTurns);
                    Assert.Equal(8, second.Policy.MaximumRequestsPerSession);
                    Assert.Equal("synthetic-second-key", credentials.Read("provider.openai"));
                }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class BlockingCredentials : IAiCredentialStore, IDisposable
    {
        private string? _secret;
        private int _read;
        public TaskCompletionSource ReadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim AllowRead { get; } = new();
        public void Save(string credentialId, string secret) => _secret = secret;
        public bool Exists(string credentialId) => _secret is not null;
        public void Delete(string credentialId) => _secret = null;
        public string? Read(string credentialId)
        {
            if (Interlocked.Increment(ref _read) == 1)
            {
                ReadEntered.TrySetResult();
                if (!AllowRead.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("synthetic credential gate timed out");
            }
            return _secret;
        }
        public void Dispose() => AllowRead.Dispose();
    }
}
