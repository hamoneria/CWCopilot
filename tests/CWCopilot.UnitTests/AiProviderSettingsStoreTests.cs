using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class AiProviderSettingsStoreTests
{
    [Fact]
    public async Task MissingFileReturnsDisabledOfflineDefaults()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-ai-{Guid.NewGuid():N}",
            "ai.json");

        AiProviderSettings settings = await new AiProviderSettingsStore(path).LoadAsync();

        Assert.False(settings.Enabled);
        Assert.Equal("offline-deterministic", settings.ProviderId);
        Assert.Null(settings.CredentialId);
    }

    [Fact]
    public async Task StoresOnlyCredentialReferenceAndNeverSecretValue()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-ai-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "ai.json");
        const string credentialId = "provider.test-provider";
        const string secretValue = "synthetic-value-must-not-be-written";
        try
        {
            AiProviderSettingsStore store = new(path);
            await store.SaveAsync(new AiProviderSettings(
                Enabled: true,
                PreviewEnabled: true,
                ProviderId: "  TEST-PROVIDER ",
                Model: "test-model",
                Endpoint: "https://synthetic.invalid/v1",
                CredentialId: credentialId,
                GigaChatScope: "gigachat_api_b2b", ConversationStyle: "custom", CustomInstructions: "Synthetic style",
                MaximumRequestsPerSession: 4, MaximumOutputTokens: 512, MaximumRetries: 2));

            string json = await File.ReadAllTextAsync(path);
            AiProviderSettings loaded = await store.LoadAsync();

            Assert.Contains(credentialId, json, StringComparison.Ordinal);
            Assert.DoesNotContain(secretValue, json, StringComparison.Ordinal);
            Assert.Equal("test-provider", loaded.ProviderId);
            Assert.Equal("GIGACHAT_API_B2B", loaded.GigaChatScope);
            Assert.True(loaded.PreviewEnabled);
            Assert.Equal("custom", loaded.ConversationStyle);
            Assert.Equal("Synthetic style", loaded.CustomInstructions);
            Assert.Equal(4, loaded.MaximumRequestsPerSession);
            Assert.Equal(512, loaded.MaximumOutputTokens);
            Assert.Equal(2, loaded.MaximumRetries);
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
    public async Task IgnoresAndRemovesLegacyEnvironmentVariableReference()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-ai-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "ai.json");
        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                path,
                """
                {
                  "Enabled": false,
                  "ProviderId": "offline-deterministic",
                  "SecretEnvironmentVariable": "LEGACY_SYNTHETIC_KEY"
                }
                """);
            AiProviderSettingsStore store = new(path);

            AiProviderSettings settings = await store.LoadAsync();
            await store.SaveAsync(settings);
            string migrated = await File.ReadAllTextAsync(path);

            Assert.Null(settings.CredentialId);
            Assert.DoesNotContain("SecretEnvironmentVariable", migrated, StringComparison.Ordinal);
            Assert.DoesNotContain("LEGACY_SYNTHETIC_KEY", migrated, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
