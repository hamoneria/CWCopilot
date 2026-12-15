using System.Net.Http.Json;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public sealed partial class AgentApiClient
{
    public async Task<AgentCwReceptionSettings> GetCwReceptionSettingsAsync(CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _httpClient.GetAsync("api/v1/audio/decoder", cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<AgentCwReceptionSettings>(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AgentCwReceptionSettings> ConfigureCwReceptionAsync(string leaseToken, AgentCwReceptionSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(settings);
        using HttpRequestMessage message = new(HttpMethod.Put, "api/v1/audio/decoder")
        {
            Content = JsonContent.Create(settings, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<AgentCwReceptionSettings>(response, cancellationToken).ConfigureAwait(false);
    }
}
