using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace CWCopilot.AI;

public sealed class GigaChatConversationProvider : IAiConversationProvider, IDisposable
{
    private static readonly Uri TokenEndpoint =
        new("https://ngw.devices.sberbank.ru:9443/api/v2/oauth");

    private readonly string _model;
    private readonly Uri _completionEndpoint;
    private readonly string _authorizationKey;
    private readonly string _scope;
    private readonly IAiHttpTransport _transport;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _accessTokenExpiresAtUtc;
    private bool _disposed;

    public GigaChatConversationProvider(
        string? model,
        Uri baseEndpoint,
        string? authorizationKey,
        string scope,
        IAiHttpTransport transport)
    {
        ArgumentNullException.ThrowIfNull(baseEndpoint);
        ArgumentNullException.ThrowIfNull(transport);
        _model = AiHttpProviderHelpers.RequireModel(model);
        _completionEndpoint = AiEndpointPolicy.Append(baseEndpoint, "chat/completions");
        _authorizationKey = NormalizeAuthorizationKey(
            AiHttpProviderHelpers.RequireCredential(authorizationKey));
        _scope = ValidateScope(scope);
        _transport = transport;
    }

    public string ProviderId => "gigachat";

    public bool UsesNetwork => true;

    public async Task<AiProviderReply> GenerateReplyAsync(
        AiReplyRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string accessToken = await GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        AiPrompt prompt = AiPromptComposer.Compose(request);
        List<object> messages = [new { role = "system", content = prompt.System }];
        messages.AddRange(prompt.Messages.Select(static item => (object)new
        {
            role = item.Role,
            content = item.Text
        }));
        object payload = new
        {
            model = _model,
            messages,
            stream = false,
            max_tokens = request.MaximumOutputTokens,
            temperature = 0.2
        };
        using HttpRequestMessage httpRequest =
            AiHttpProviderHelpers.CreateJsonPost(_completionEndpoint, payload);
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using JsonDocument response = await _transport.SendJsonAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);
        string body = AiHttpProviderHelpers.ExtractRequiredString(
            response.RootElement,
            "GigaChat did not return text in choices[0].message.content.",
            "choices",
            "[0]",
            "message",
            "content");
        return new AiProviderReply(body);
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (HasUsableToken())
        {
            return _accessToken!;
        }

        await _tokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (HasUsableToken())
            {
                return _accessToken!;
            }

            using HttpRequestMessage request = new(HttpMethod.Post, TokenEndpoint)
            {
                Content = new FormUrlEncodedContent(
                    new Dictionary<string, string> { ["scope"] = _scope })
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("RqUID", Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture));
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Basic", _authorizationKey);
            using JsonDocument response = await _transport.SendJsonAsync(request, cancellationToken)
                .ConfigureAwait(false);
            JsonElement root = response.RootElement;
            string token = AiHttpProviderHelpers.ExtractRequiredString(
                root,
                "GigaChat did not return an access token.",
                "access_token");
            if (!root.TryGetProperty("expires_at", out JsonElement expiresElement) ||
                !TryReadExpiration(expiresElement, out DateTimeOffset expiresAt))
            {
                throw AiHttpProviderHelpers.InvalidResponse(
                    "GigaChat did not return the access token lifetime.");
            }

            _accessToken = token;
            _accessTokenExpiresAtUtc = expiresAt;
            return token;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private bool HasUsableToken() =>
        !string.IsNullOrEmpty(_accessToken) &&
        _accessTokenExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(1);

    private static bool TryReadExpiration(JsonElement element, out DateTimeOffset expiresAt)
    {
        expiresAt = default;
        long value;
        bool parsed = element.ValueKind == JsonValueKind.Number
            ? element.TryGetInt64(out value)
            : long.TryParse(element.ValueKind == JsonValueKind.String ? element.GetString() : null,
                NumberStyles.None, CultureInfo.InvariantCulture, out value);
        if (!parsed || value <= 0) return false;
        try
        {
            // Официальные варианты OAuth возвращают epoch в секундах либо миллисекундах.
            expiresAt = value >= 100_000_000_000
                ? DateTimeOffset.FromUnixTimeMilliseconds(value)
                : DateTimeOffset.FromUnixTimeSeconds(value);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            return expiresAt > now && expiresAt <= now.AddDays(1);
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private static string NormalizeAuthorizationKey(string value) =>
        value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)
            ? value[6..].Trim()
            : value;

    private static string ValidateScope(string scope)
    {
        string normalized = string.IsNullOrWhiteSpace(scope)
            ? "GIGACHAT_API_PERS"
            : scope.Trim().ToUpperInvariant();
        return normalized is "GIGACHAT_API_PERS" or "GIGACHAT_API_B2B" or "GIGACHAT_API_CORP"
            ? normalized
            : throw new AiProviderException(
                "gigachat_scope_invalid",
                "The GigaChat API scope is unknown.");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _accessToken = null;
        _tokenGate.Dispose();
    }
}
