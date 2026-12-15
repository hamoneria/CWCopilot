using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace CWCopilot.AI;

public sealed class YandexConversationProvider : IAiConversationProvider
{
    private readonly string _modelUri;
    private readonly Uri _endpoint;
    private readonly string _credential;
    private readonly IAiHttpTransport _transport;

    public YandexConversationProvider(
        string? modelUri,
        Uri baseEndpoint,
        string? credential,
        IAiHttpTransport transport)
    {
        ArgumentNullException.ThrowIfNull(baseEndpoint);
        ArgumentNullException.ThrowIfNull(transport);
        _modelUri = AiHttpProviderHelpers.RequireModel(modelUri);
        _endpoint = AiEndpointPolicy.Append(baseEndpoint, "responses");
        _credential = AiHttpProviderHelpers.RequireCredential(credential);
        _transport = transport;
    }

    public string ProviderId => "yandex";

    public bool UsesNetwork => true;

    public async Task<AiProviderReply> GenerateReplyAsync(
        AiReplyRequest request,
        CancellationToken cancellationToken = default)
    {
        AiPrompt prompt = AiPromptComposer.Compose(request);
        StringBuilder input = new(prompt.System);
        foreach (AiPromptMessage message in prompt.Messages)
        {
            input.AppendLine();
            input.Append(message.Role);
            input.Append(": ");
            input.Append(message.Text);
        }

        object payload = new
        {
            model = _modelUri,
            temperature = 0.2,
            max_output_tokens = request.MaximumOutputTokens,
            input = input.ToString()
        };
        using HttpRequestMessage httpRequest =
            AiHttpProviderHelpers.CreateJsonPost(_endpoint, payload);
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Api-Key", _credential);

        using JsonDocument response = await _transport.SendJsonAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);
        string body = ExtractResponseText(response.RootElement);
        return new AiProviderReply(body);
    }

    private static string ExtractResponseText(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("output_text", out JsonElement outputText) &&
            outputText.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(outputText.GetString()))
        {
            return outputText.GetString()!;
        }

        List<string> parts = [];
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("output", out JsonElement output) &&
            output.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in output.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("content", out JsonElement content) ||
                    content.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement part in content.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.Object &&
                        part.TryGetProperty("text", out JsonElement text) &&
                        text.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(text.GetString()))
                    {
                        parts.Add(text.GetString()!);
                    }
                }
            }
        }

        return parts.Count > 0
            ? string.Join(Environment.NewLine, parts)
            : throw AiHttpProviderHelpers.InvalidResponse(
                "YandexGPT did not return text in the Responses API result.");
    }
}
