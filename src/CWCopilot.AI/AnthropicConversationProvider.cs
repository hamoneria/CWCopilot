using System.Text.Json;

namespace CWCopilot.AI;

public sealed class AnthropicConversationProvider : IAiConversationProvider
{
    private readonly string _model;
    private readonly Uri _endpoint;
    private readonly string _credential;
    private readonly IAiHttpTransport _transport;

    public AnthropicConversationProvider(
        string? model,
        Uri baseEndpoint,
        string? credential,
        IAiHttpTransport transport)
    {
        ArgumentNullException.ThrowIfNull(baseEndpoint);
        ArgumentNullException.ThrowIfNull(transport);
        _model = AiHttpProviderHelpers.RequireModel(model);
        _endpoint = AiEndpointPolicy.Append(baseEndpoint, "messages");
        _credential = AiHttpProviderHelpers.RequireCredential(credential);
        _transport = transport;
    }

    public string ProviderId => "anthropic";

    public bool UsesNetwork => true;

    public async Task<AiProviderReply> GenerateReplyAsync(
        AiReplyRequest request,
        CancellationToken cancellationToken = default)
    {
        AiPrompt prompt = AiPromptComposer.Compose(request);
        object payload = new
        {
            model = _model,
            max_tokens = request.MaximumOutputTokens,
            temperature = 0.2,
            system = prompt.System,
            messages = prompt.Messages.Select(static item => new
            {
                role = item.Role,
                content = item.Text
            })
        };
        using HttpRequestMessage httpRequest =
            AiHttpProviderHelpers.CreateJsonPost(_endpoint, payload);
        httpRequest.Headers.Add("x-api-key", _credential);
        httpRequest.Headers.Add("anthropic-version", "2023-06-01");

        using JsonDocument response = await _transport.SendJsonAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);
        string body = AiHttpProviderHelpers.ExtractRequiredString(
            response.RootElement,
            "Anthropic did not return text in content[0].text.",
            "content",
            "[0]",
            "text");
        return new AiProviderReply(body);
    }
}
