using System.Net.Http.Json;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public sealed partial class AgentApiClient : IAgentAiSettingsClient
{
    public Task<AgentAiSettingsResponse> GetAiSettingsAsync(CancellationToken cancellationToken = default) =>
        GetRequiredAsync<AgentAiSettingsResponse>("api/v1/settings/ai", cancellationToken);

    public Task<AgentAiSettingsResponse> UpdateAiSettingsAsync(UpdateAgentAiSettingsRequest request,
        CancellationToken cancellationToken = default) => SendAiSettingsAsync<AgentAiSettingsResponse>(
            HttpMethod.Put, "api/v1/settings/ai", request, cancellationToken);

    public Task<AgentAiTestResponse> TestAiSettingsAsync(TestAgentAiSettingsRequest request,
        CancellationToken cancellationToken = default) => SendAiSettingsAsync<AgentAiTestResponse>(
            HttpMethod.Post, "api/v1/settings/ai/test", request, cancellationToken);

    private async Task<T> SendAiSettingsAsync<T>(HttpMethod method, string path, object body,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(method, path) { Content = JsonContent.Create(body, options: JsonOptions) };
        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }
}
