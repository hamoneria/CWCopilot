using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CWCopilot.AI;

namespace CWCopilot.UnitTests;

public sealed class AiNetworkProviderTests
{
    [Fact]
    public async Task OpenAiCompatibleUsesBearerAndModernTokenLimitForOpenAi()
    {
        CapturedRequest? captured = null;
        using SafeAiHttpTransport transport = CreateTransport(request =>
        {
            captured = Capture(request);
            return JsonResponse("""
                {"choices":[{"message":{"content":"TNX FER TEST"}}]}
                """);
        });
        OpenAiCompatibleConversationProvider provider = new(
            "openai",
            "synthetic-model",
            new Uri("https://api.openai.com/v1/"),
            "synthetic-api-key",
            transport,
            useModernTokenLimit: true);

        AiProviderReply reply = await provider.GenerateReplyAsync(CreateRequest() with
        { MaximumOutputTokens = 512, CustomInstructions = "Use short friendly replies." });

        Assert.Equal("TNX FER TEST", reply.Body);
        Assert.NotNull(captured);
        Assert.Equal("https://api.openai.com/v1/chat/completions", captured.Uri.AbsoluteUri);
        Assert.Equal("Bearer", captured.Authorization?.Scheme);
        Assert.Equal("synthetic-api-key", captured.Authorization?.Parameter);
        using JsonDocument body = JsonDocument.Parse(captured.Body);
        Assert.Equal("synthetic-model", body.RootElement.GetProperty("model").GetString());
        Assert.Equal(512, body.RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.Contains("Use short friendly replies.", captured.Body, StringComparison.Ordinal);
        Assert.False(body.RootElement.TryGetProperty("max_tokens", out _));
        Assert.Contains(
            body.RootElement.GetProperty("messages").EnumerateArray(),
            static message => message.GetProperty("role").GetString() == "system");
    }

    [Fact]
    public async Task AnthropicUsesNativeMessagesContract()
    {
        CapturedRequest? captured = null;
        using SafeAiHttpTransport transport = CreateTransport(request =>
        {
            captured = Capture(request);
            return JsonResponse("""
                {"content":[{"type":"text","text":"WX HR FINE"}]}
                """);
        });
        AnthropicConversationProvider provider = new(
            "synthetic-claude-model",
            new Uri("https://api.anthropic.com/v1/"),
            "synthetic-anthropic-key",
            transport);

        AiProviderReply reply = await provider.GenerateReplyAsync(CreateRequest());

        Assert.Equal("WX HR FINE", reply.Body);
        Assert.NotNull(captured);
        Assert.Equal("https://api.anthropic.com/v1/messages", captured.Uri.AbsoluteUri);
        Assert.Equal("synthetic-anthropic-key", captured.Headers["x-api-key"]);
        Assert.Equal("2023-06-01", captured.Headers["anthropic-version"]);
        using JsonDocument body = JsonDocument.Parse(captured.Body);
        Assert.Equal("synthetic-claude-model", body.RootElement.GetProperty("model").GetString());
        Assert.Equal(128, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal(JsonValueKind.String, body.RootElement.GetProperty("system").ValueKind);
    }

    [Fact]
    public async Task YandexUsesResponsesApiAndApiKeyScheme()
    {
        CapturedRequest? captured = null;
        using SafeAiHttpTransport transport = CreateTransport(request =>
        {
            captured = Capture(request);
            return JsonResponse("""
                {"id":"synthetic-response","status":"completed","output_text":"RIG TEST RADIO"}
                """);
        });
        YandexConversationProvider provider = new(
            "gpt://synthetic-folder/synthetic-model/latest",
            new Uri("https://ai.api.cloud.yandex.net/v1/"),
            "synthetic-yandex-key",
            transport);

        AiProviderReply reply = await provider.GenerateReplyAsync(CreateRequest());

        Assert.Equal("RIG TEST RADIO", reply.Body);
        Assert.NotNull(captured);
        Assert.Equal(
            "https://ai.api.cloud.yandex.net/v1/responses",
            captured.Uri.AbsoluteUri);
        Assert.Equal("Api-Key", captured.Authorization?.Scheme);
        using JsonDocument body = JsonDocument.Parse(captured.Body);
        Assert.Equal(
            "gpt://synthetic-folder/synthetic-model/latest",
            body.RootElement.GetProperty("model").GetString());
        Assert.Equal(128, body.RootElement.GetProperty("max_output_tokens").GetInt32());
        Assert.Contains(
            "Prepare one concise amateur-radio CW reply",
            body.RootElement.GetProperty("input").GetString(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task YandexReadsTextFromStandardResponsesOutputArray()
    {
        using SafeAiHttpTransport transport = CreateTransport(_ => JsonResponse("""
            {
              "id":"synthetic-response",
              "status":"completed",
              "output":[
                {
                  "type":"message",
                  "role":"assistant",
                  "content":[
                    {"type":"output_text","text":"RIG TEST RADIO"}
                  ]
                }
              ]
            }
            """));
        YandexConversationProvider provider = new(
            "gpt://synthetic-folder/synthetic-model/latest",
            new Uri("https://ai.api.cloud.yandex.net/v1/"),
            "synthetic-yandex-key",
            transport);

        AiProviderReply reply = await provider.GenerateReplyAsync(CreateRequest());

        Assert.Equal("RIG TEST RADIO", reply.Body);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GigaChatObtainsAndReusesShortLivedAccessToken(bool milliseconds, bool asString)
    {
        List<CapturedRequest> requests = [];
        DateTimeOffset expiry = DateTimeOffset.UtcNow.AddMinutes(30);
        long expiresAt = milliseconds ? expiry.ToUnixTimeMilliseconds() : expiry.ToUnixTimeSeconds();
        string encodedExpiry = expiresAt.ToString(CultureInfo.InvariantCulture);
        if (asString) encodedExpiry = "\"" + encodedExpiry + "\"";
        using SafeAiHttpTransport transport = CreateTransport(request =>
        {
            requests.Add(Capture(request));
            return request.RequestUri!.AbsolutePath.EndsWith("/oauth", StringComparison.Ordinal)
                ? JsonResponse($"{{\"access_token\":\"synthetic-access-token\",\"expires_at\":{encodedExpiry}}}")
                : JsonResponse("""
                    {"choices":[{"message":{"content":"TNX FER CALL"}}]}
                    """);
        });
        GigaChatConversationProvider provider = new(
            "GigaChat",
            new Uri("https://gigachat.devices.sberbank.ru/api/v1/"),
            "Basic synthetic-authorization-key",
            "GIGACHAT_API_PERS",
            transport);

        AiProviderReply first = await provider.GenerateReplyAsync(CreateRequest());
        AiProviderReply second = await provider.GenerateReplyAsync(CreateRequest());

        Assert.Equal("TNX FER CALL", first.Body);
        Assert.Equal("TNX FER CALL", second.Body);
        Assert.Equal(3, requests.Count);
        CapturedRequest oauth = requests[0];
        Assert.Equal("https://ngw.devices.sberbank.ru:9443/api/v2/oauth", oauth.Uri.AbsoluteUri);
        Assert.Equal("Basic", oauth.Authorization?.Scheme);
        Assert.Equal("synthetic-authorization-key", oauth.Authorization?.Parameter);
        Assert.Contains("scope=GIGACHAT_API_PERS", oauth.Body, StringComparison.Ordinal);
        Assert.All(
            requests.Skip(1),
            request =>
            {
                Assert.Equal("Bearer", request.Authorization?.Scheme);
                Assert.Equal("synthetic-access-token", request.Authorization?.Parameter);
                using JsonDocument body = JsonDocument.Parse(request.Body);
                Assert.Equal(128, body.RootElement.GetProperty("max_tokens").GetInt32());
            });
        provider.Dispose();
    }

    [Fact]
    public void FactoryDoesNotLeakCredentialThroughOptionsOrException()
    {
        const string secret = "synthetic-private-key";
        AiProviderClientOptions options = new(
            "openai",
            "synthetic-model",
            "https://untrusted.example.test/v1",
            secret);

        AiProviderException exception = Assert.Throws<AiProviderException>(() =>
            new AiConversationProviderFactory().Create(options));

        Assert.DoesNotContain(secret, options.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, exception.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("9223372036854775807")]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("\"not-a-time\"")]
    [InlineData("1e60")]
    [InlineData("[1]")]
    public async Task GigaChatRejectsMalformedLifetimeWithoutLeakingOrCachingToken(string invalidExpiry)
    {
        int authorizations = 0, completions = 0;
        using SafeAiHttpTransport transport = CreateTransport(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/oauth", StringComparison.Ordinal))
            {
                authorizations++;
                string expires = authorizations == 1 ? invalidExpiry
                    : DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                return JsonResponse($"{{\"access_token\":\"synthetic-private-access\",\"expires_at\":{expires}}}");
            }
            completions++;
            return JsonResponse("""{"choices":[{"message":{"content":"TNX"}}]}""");
        });
        using GigaChatConversationProvider provider = new("GigaChat", new("https://gigachat.devices.sberbank.ru/api/v1/"),
            "synthetic-key", "GIGACHAT_API_PERS", transport);
        AiProviderException failure = await Assert.ThrowsAsync<AiProviderException>(() => provider.GenerateReplyAsync(CreateRequest()));
        Assert.Equal("invalid_response", failure.Code);
        Assert.DoesNotContain("synthetic-private-access", failure.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, completions);
        Assert.Equal("TNX", (await provider.GenerateReplyAsync(CreateRequest())).Body);
        Assert.Equal(2, authorizations);
        Assert.Equal(1, completions);
    }

    private static AiReplyRequest CreateRequest() => new(
        AiConversationMode.Chat,
        "XX0TEST",
        "XX1TEST",
        "XX0TEST DE XX1TEST WX BK",
        [new AiConversationTurn(AiConversationRole.LocalOperator, "TNX")],
        [new AiSharedFact("qth", "TESTVILLE")],
        72);

    [Fact]
    public void GigaChatUsesCurrentOfficialEndpointAndStillAcceptsSavedLegacyAddress()
    {
        AiProviderDescriptor provider = AiProviderCatalog.GetRequired("gigachat");
        Assert.Equal("https://api.giga.chat/v1/", AiEndpointPolicy.Resolve(provider, null).AbsoluteUri);
        Assert.Equal("https://gigachat.devices.sberbank.ru/api/v1/", AiEndpointPolicy.Resolve(provider,
            "https://gigachat.devices.sberbank.ru/api/v1").AbsoluteUri);
        AiProviderException failure = Assert.Throws<AiProviderException>(() => AiEndpointPolicy.Resolve(provider,
            "https://synthetic.invalid/v1"));
        Assert.Equal("endpoint_fixed", failure.Code);
    }

    private static SafeAiHttpTransport CreateTransport(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory) =>
        new(new StubHandler(responseFactory));

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static CapturedRequest Capture(HttpRequestMessage request)
    {
        Dictionary<string, string> headers = request.Headers
            .Where(static item => !item.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(
                static item => item.Key,
                static item => string.Join(",", item.Value),
                StringComparer.OrdinalIgnoreCase);
        return new CapturedRequest(
            request.RequestUri!,
            request.Headers.Authorization,
            headers,
            request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty);
    }

    private sealed record CapturedRequest(
        Uri Uri,
        AuthenticationHeaderValue? Authorization,
        IReadOnlyDictionary<string, string> Headers,
        string Body);

    private sealed class StubHandler(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
