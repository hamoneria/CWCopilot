using System.Text.Json;
using CWCopilot.Agent;
using CWCopilot.AI;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class AiProviderStyleMatrixTests
{
    private static readonly string[] Styles = ["formal", "chat", "custom"];
    public static IEnumerable<object[]> Cases => AiProviderCatalog.Providers.SelectMany(static provider =>
        Styles.Select(style => new object[] { provider.Id, style }));

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task EveryProviderRespectsStyleAndOutputLimitWithoutLiveKeysOrNetwork(string providerId, string style)
    {
        AiProviderDescriptor descriptor = AiProviderCatalog.GetRequired(providerId);
        if (style == "formal")
        {
            string root = Path.Combine(Path.GetTempPath(), "cw-formal-policy-" + Guid.NewGuid().ToString("N"));
            try
            {
                CWCopilotDataPaths paths = new(root, root, true);
                await new AiProviderSettingsStore(Path.Combine(paths.MachineSettingsDirectory, "ai-provider.json"))
                    .SaveAsync(new(Enabled: true, ProviderId: providerId, ConversationStyle: style));
                using AgentAiSettingsService service = new(paths, new EmptyCredentials());
                AgentAiRuntimeSettings runtime = await service.CreateRuntimeAsync(CancellationToken.None);
                using (runtime.Provider)
                {
                    Assert.Equal("formal", runtime.Policy.ConversationStyle);
                    Assert.False(runtime.Provider.Provider.UsesNetwork);
                }
            }
            finally { Directory.Delete(root, true); }
            return;
        }
        CapturingTransport transport = new();
        AiConversationProviderFactory factory = new(() => transport);
        using AiConversationProviderHandle handle = factory.Create(new(providerId, "synthetic-model",
            providerId == "openai-compatible" ? "https://synthetic.invalid/v1" : null, "synthetic-key"));
        using AiSessionPolicyProvider limited = new(handle.Provider, new(style, style == "custom" ? "Synthetic friendly style" : null,
            MaximumRequestsPerSession: 1, MaximumOutputTokens: 512, MaximumRetries: 0));
        AiProviderReply reply = await limited.GenerateReplyAsync(new(AiConversationMode.Chat, "XX0TEST", "XX1TEST",
            "XX0TEST DE XX1TEST TEST BK", [], [], 72));
        Assert.False(string.IsNullOrWhiteSpace(reply.Body));
        Assert.Equal(0, limited.RequestsRemaining);
        if (descriptor.Protocol == AiProviderProtocol.Offline) Assert.Null(transport.Body);
        else
        {
            Assert.NotNull(transport.Body);
            using JsonDocument body = JsonDocument.Parse(transport.Body);
            string tokenField = providerId == "openai" ? "max_completion_tokens"
                : descriptor.Protocol == AiProviderProtocol.YandexResponses ? "max_output_tokens" : "max_tokens";
            Assert.Equal(512, body.RootElement.GetProperty(tokenField).GetInt32());
            if (style == "custom") Assert.Contains("Synthetic friendly style", transport.Body, StringComparison.Ordinal);
            else Assert.DoesNotContain("Synthetic friendly style", transport.Body, StringComparison.Ordinal);
        }
    }

    private sealed class CapturingTransport : IAiHttpTransport
    {
        public string? Body { get; private set; }
        public async Task<JsonDocument> SendJsonAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/oauth", StringComparison.Ordinal))
                return JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new
                { access_token = "synthetic-access", expires_at = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeMilliseconds() }));
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return JsonDocument.Parse("""{"choices":[{"message":{"content":"TNX"}}],"content":[{"type":"text","text":"TNX"}],"output_text":"TNX"}""");
        }
    }

    private sealed class EmptyCredentials : IAiCredentialStore
    {
        public string? Read(string credentialId) => throw new InvalidOperationException("Formal style must not read credentials.");
        public bool Exists(string credentialId) => false;
        public void Save(string credentialId, string secret) => throw new NotSupportedException();
        public void Delete(string credentialId) => throw new NotSupportedException();
    }
}
