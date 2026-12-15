using System.Text.Json;
using CWCopilot.AI;
using CWCopilot.Cli;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.IntegrationTests;

public sealed class AiProviderTestCliCommandTests
{
    [Fact]
    public async Task RequiresExplicitSyntheticRequestConfirmation()
    {
        using StringWriter output = new();

        int exitCode = await AiProviderTestCliCommand.RunAsync(
            ["ai", "provider-test"],
            output,
            new AiProviderSettingsStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "ai.json")),
            new FakeCredentialStore());

        Assert.Equal(2, exitCode);
        Assert.Contains(AiProviderTestCliCommand.Confirmation, output.ToString(), StringComparison.Ordinal);
        Assert.Contains("TX is unavailable", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UsesSavedCredentialButPrintsMetadataOnly()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-ai-provider-test-{Guid.NewGuid():N}");
        const string secret = "synthetic-private-key";
        try
        {
            AiProviderSettingsStore store = new(Path.Combine(directory, "ai.json"));
            await store.SaveAsync(new AiProviderSettings(
                ProviderId: "openai",
                Model: "synthetic-model",
                Endpoint: "https://api.openai.com/v1",
                CredentialId: "provider.openai"));
            FakeCredentialStore credentials = new();
            credentials.Save("provider.openai", secret);
            AiConversationProviderFactory factory = new(
                () => new SyntheticTransport(secret));
            using StringWriter output = new();

            int exitCode = await AiProviderTestCliCommand.RunAsync(
                ["ai", "provider-test", "--confirm", AiProviderTestCliCommand.Confirmation],
                output,
                store,
                credentials,
                new AiProviderConnectionTester(factory));

            string text = output.ToString();
            Assert.Equal(0, exitCode);
            Assert.Contains("PASS", text, StringComparison.Ordinal);
            Assert.Contains("synthetic=true", text, StringComparison.Ordinal);
            Assert.Contains("TX=false", text, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain("PRIVATE RESPONSE", text, StringComparison.Ordinal);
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
    public async Task RejectsCredentialReferenceBelongingToAnotherProvider()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-ai-provider-test-{Guid.NewGuid():N}");
        try
        {
            AiProviderSettingsStore store = new(Path.Combine(directory, "ai.json"));
            await store.SaveAsync(new AiProviderSettings(
                ProviderId: "openai",
                Model: "synthetic-model",
                Endpoint: "https://api.openai.com/v1",
                CredentialId: "provider.anthropic"));
            FakeCredentialStore credentials = new();
            credentials.Save("provider.anthropic", "synthetic-unrelated-secret");
            using StringWriter output = new();

            int exitCode = await AiProviderTestCliCommand.RunAsync(
                ["ai", "provider-test", "--confirm", AiProviderTestCliCommand.Confirmation],
                output,
                store,
                credentials);

            Assert.Equal(7, exitCode);
            Assert.Contains(
                "does not match",
                output.ToString(),
                StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-unrelated-secret", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private sealed class SyntheticTransport(string expectedSecret) : IAiHttpTransport
    {
        public Task<JsonDocument> SendJsonAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(expectedSecret, request.Headers.Authorization?.Parameter);
            return Task.FromResult(JsonDocument.Parse(
                """
                {"choices":[{"message":{"content":"PRIVATE RESPONSE"}}]}
                """));
        }
    }

    private sealed class FakeCredentialStore : IAiCredentialStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public void Save(string credentialId, string secret) => _values[credentialId] = secret;

        public string? Read(string credentialId) =>
            _values.TryGetValue(credentialId, out string? value) ? value : null;

        public bool Exists(string credentialId) => _values.ContainsKey(credentialId);

        public void Delete(string credentialId) => _values.Remove(credentialId);
    }
}
