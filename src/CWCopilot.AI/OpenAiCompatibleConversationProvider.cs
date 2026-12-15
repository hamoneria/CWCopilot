using System.Net.Http.Headers;
using System.Text.Json;

namespace CWCopilot.AI;

public sealed class OpenAiCompatibleConversationProvider : IAiConversationProvider
{
    private readonly string _model;
    private readonly Uri _endpoint;
    private readonly string? _credential;
    private readonly IAiHttpTransport _transport;
    private readonly bool _useModernTokenLimit;

    public OpenAiCompatibleConversationProvider(
        string providerId,
        string? model,
        Uri baseEndpoint,
        string? credential,
        IAiHttpTransport transport,
        bool useModernTokenLimit = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(baseEndpoint);
        ArgumentNullException.ThrowIfNull(transport);
        ProviderId = providerId.Trim();
        _model = AiHttpProviderHelpers.RequireModel(model);
        _endpoint = AiEndpointPolicy.Append(baseEndpoint, "chat/completions");
        _credential = AiHttpProviderHelpers.OptionalCredential(credential);
        _transport = transport;
        _useModernTokenLimit = useModernTokenLimit;
    }

    public string ProviderId { get; }

    public bool UsesNetwork => true;

    public async Task<AiProviderReply> GenerateReplyAsync(
        AiReplyRequest request,
        CancellationToken cancellationToken = default)
    {
        AiPrompt prompt = AiPromptComposer.Compose(request);
        List<object> messages = [new { role = "system", content = prompt.System }];
        messages.AddRange(prompt.Messages.Select(static item => (object)new
        {
            role = item.Role,
            content = item.Text
        }));
        Dictionary<string, object> payload = new(StringComparer.Ordinal)
        {
            ["model"] = _model,
            ["messages"] = messages,
            ["stream"] = false,
            ["temperature"] = 0.2
        };
        payload[_useModernTokenLimit ? "max_completion_tokens" : "max_tokens"] = request.MaximumOutputTokens;

        using HttpRequestMessage httpRequest =
            AiHttpProviderHelpers.CreateJsonPost(_endpoint, payload);
        if (_credential is not null)
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _credential);
        }

        using JsonDocument response = await _transport.SendJsonAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);
        string body = AiHttpProviderHelpers.ExtractRequiredString(
            response.RootElement,
            "The AI provider did not return text in choices[0].message.content.",
            "choices",
            "[0]",
            "message",
            "content");
        return new AiProviderReply(body);
    }
}
