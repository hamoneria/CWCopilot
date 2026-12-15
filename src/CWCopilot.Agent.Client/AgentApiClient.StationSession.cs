using System.Net.Http.Json;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public sealed partial class AgentApiClient : IAgentStationSessionClient
{
    public Task<StationSessionSnapshot> GetStationSessionAsync(CancellationToken cancellationToken = default) =>
        GetRequiredAsync<StationSessionSnapshot>("api/v1/session", cancellationToken);

    public Task<StationSessionSnapshot> UpdateStationSessionAsync(string leaseToken,
        UpdateStationSessionRequest request, CancellationToken cancellationToken = default) =>
        SendStationSessionAsync(HttpMethod.Put, "api/v1/session", leaseToken, request, cancellationToken);

    public Task<StationSessionSnapshot> StartStationSessionAsync(string leaseToken,
        StartStationSessionRequest request, CancellationToken cancellationToken = default) =>
        SendStationSessionAsync(HttpMethod.Post, "api/v1/session/start", leaseToken, request, cancellationToken);

    public Task<StationSessionSnapshot> PauseStationSessionAsync(PauseStationSessionRequest request,
        CancellationToken cancellationToken = default) =>
        SendStationSessionAsync(HttpMethod.Post, "api/v1/session/pause", null, request, cancellationToken);

    public Task<StationSessionSnapshot> RecoverStationSessionAsync(string leaseToken,
        RecoverStationSessionRequest request, CancellationToken cancellationToken = default) =>
        SendStationSessionAsync(HttpMethod.Post, "api/v1/session/recover", leaseToken, request, cancellationToken);

    private async Task<StationSessionSnapshot> SendStationSessionAsync(HttpMethod method, string path,
        string? leaseToken, object body, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(method, path);
        if (leaseToken is not null) request.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        request.Content = JsonContent.Create(body, options: JsonOptions);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<StationSessionSnapshot>(response, cancellationToken).ConfigureAwait(false);
    }
}
