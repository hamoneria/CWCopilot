using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public sealed partial class AgentApiClient : IAgentApiClient, IAgentLogbookClient
{
    public static readonly Uri DefaultBaseAddress = new("http://127.0.0.1:7310/");

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private const string ErrorCodeKey = "CWCopilot.StationErrorCode";
    private readonly HttpClient _httpClient;
    private readonly HttpClient _eventHttpClient;

    public AgentApiClient(
        HttpClient httpClient,
        Uri? baseAddress = null,
        string? accessToken = null,
        string? clientInstance = null,
        HttpClient? eventHttpClient = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _eventHttpClient = eventHttpClient ?? _httpClient;
        Uri normalizedBaseAddress = NormalizeBaseAddress(baseAddress ?? DefaultBaseAddress);
        ConfigureClient(_httpClient, normalizedBaseAddress, accessToken, clientInstance);
        if (!ReferenceEquals(_eventHttpClient, _httpClient))
        {
            ConfigureClient(_eventHttpClient, normalizedBaseAddress, accessToken, clientInstance);
        }
    }

    private static void ConfigureClient(
        HttpClient client,
        Uri baseAddress,
        string? accessToken,
        string? clientInstance)
    {
        client.BaseAddress = baseAddress;
        if (!string.IsNullOrWhiteSpace(accessToken))
        {
            client.DefaultRequestHeaders.Add(
                AgentProtocol.AccessTokenHeaderName,
                accessToken.Trim());
        }

        if (!string.IsNullOrWhiteSpace(clientInstance))
        {
            client.DefaultRequestHeaders.Add(
                AgentProtocol.ClientInstanceHeaderName,
                clientInstance.Trim());
        }
    }

    public Task<AgentHealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) =>
        GetRequiredAsync<AgentHealthResponse>("api/v1/health", cancellationToken);

    public Task<AgentStatusResponse> GetStatusAsync(CancellationToken cancellationToken = default) =>
        GetRequiredAsync<AgentStatusResponse>("api/v1/status", cancellationToken);

    public Task<AgentSettingsResponse> GetSettingsAsync(CancellationToken cancellationToken = default) =>
        GetRequiredAsync<AgentSettingsResponse>("api/v1/settings", cancellationToken);

    public Task<AgentStationProfilesResponse> GetStationProfilesAsync(
        CancellationToken cancellationToken = default) =>
        GetRequiredAsync<AgentStationProfilesResponse>(
            "api/v1/settings/stations",
            cancellationToken);

    public Task<AgentStationProfilesResponse> ApplyStationProfilesAsync(
        string leaseToken,
        ApplyAgentStationProfilesRequest request,
        CancellationToken cancellationToken = default) =>
        SendStationProfileAsync(
            HttpMethod.Put,
            "api/v1/settings/stations",
            leaseToken,
            request,
            cancellationToken);

    public Task<AgentStationProfilesResponse> CreateStationProfileAsync(
        string leaseToken,
        CreateAgentStationProfileRequest request,
        CancellationToken cancellationToken = default) =>
        SendStationProfileAsync(
            HttpMethod.Post,
            "api/v1/settings/stations",
            leaseToken,
            request,
            cancellationToken);

    public Task<AgentStationProfilesResponse> UpdateStationProfileAsync(
        string leaseToken,
        string profileId,
        UpdateAgentStationProfileRequest request,
        CancellationToken cancellationToken = default) =>
        SendStationProfileAsync(
            HttpMethod.Put,
            $"api/v1/settings/stations/{EscapeProfileId(profileId)}",
            leaseToken,
            request,
            cancellationToken);

    public Task<AgentStationProfilesResponse> DeleteStationProfileAsync(
        string leaseToken,
        string profileId,
        CancellationToken cancellationToken = default) =>
        SendStationProfileAsync<object>(
            HttpMethod.Delete,
            $"api/v1/settings/stations/{EscapeProfileId(profileId)}",
            leaseToken,
            body: null,
            cancellationToken);

    public Task<AgentStationProfilesResponse> ActivateStationProfileAsync(
        string leaseToken,
        string profileId,
        CancellationToken cancellationToken = default) =>
        SendStationProfileAsync<object>(
            HttpMethod.Post,
            $"api/v1/settings/stations/{EscapeProfileId(profileId)}/activate",
            leaseToken,
            body: null,
            cancellationToken);

    public Task<AgentHardwareDiscoveryResponse> GetHardwareDiscoveryAsync(
        CancellationToken cancellationToken = default) =>
        GetRequiredAsync<AgentHardwareDiscoveryResponse>(
            "api/v1/settings/hardware/discovery",
            cancellationToken);

    public Task<AgentLogbookResponse> GetLogbookAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 500);
        return GetRequiredAsync<AgentLogbookResponse>(
            $"api/v1/logbook?limit={limit.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            cancellationToken);
    }

    public Task<AgentDiagnosticsResponse> GetDiagnosticsAsync(
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        return GetRequiredAsync<AgentDiagnosticsResponse>(
            $"api/v1/diagnostics?limit={limit.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            cancellationToken);
    }

    public async Task<AgentLogbookEntry> AppendQsoLogAsync(
        string leaseToken,
        AppendQsoLogRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(HttpMethod.Post, "api/v1/logbook")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<AgentLogbookEntry>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<WorkedBeforeResponse> CheckWorkedBeforeAsync(
        CheckWorkedBeforeRequest request,
        string? leaseToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(HttpMethod.Post, "api/v1/logbook/worked-before")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        if (!string.IsNullOrWhiteSpace(leaseToken))
        {
            message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        }

        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<WorkedBeforeResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AgentOperatorProfile> UpdateOperatorProfileAsync(
        string leaseToken,
        UpdateOperatorProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(HttpMethod.Put, "api/v1/settings/operator")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<AgentOperatorProfile>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AgentHardwareSettings> UpdateTransmitBandsAsync(
        string leaseToken,
        UpdateTransmitBandsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(
            HttpMethod.Put,
            "api/v1/settings/hardware/transmit-bands")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<AgentHardwareSettings>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AgentHardwareSettings> UpdateHardwareProfileAsync(
        string leaseToken,
        UpdateHardwareProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(HttpMethod.Put, "api/v1/settings/hardware")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<AgentHardwareSettings>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<StopResponse> StopAsync(CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _httpClient.PostAsync(
                "api/v1/control/stop",
                content: null,
                cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<StopResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    public Task<QsoRobotArmStatus> GetQsoRobotArmStatusAsync(
        CancellationToken cancellationToken = default) =>
        GetRequiredAsync<QsoRobotArmStatus>("api/v1/robot/arm", cancellationToken);

    public async Task<QsoRobotArmStatus> ArmQsoRobotAsync(
        string leaseToken,
        QsoRobotArmRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(HttpMethod.Post, "api/v1/robot/arm")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<QsoRobotArmStatus>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<QsoRobotArmStatus> DisarmQsoRobotAsync(
        string leaseToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        using HttpRequestMessage message = new(HttpMethod.Delete, "api/v1/robot/arm");
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<QsoRobotArmStatus>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OperatorLeaseResponse> AcquireLeaseAsync(
        AcquireOperatorLeaseRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using HttpResponseMessage response = await _httpClient.PostAsJsonAsync(
                "api/v1/operator/lease",
                request,
                JsonOptions,
                cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<OperatorLeaseResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OperatorLeaseResponse> RenewLeaseAsync(
        string leaseToken,
        RenewOperatorLeaseRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(HttpMethod.Post, "api/v1/operator/lease/renew")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<OperatorLeaseResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task ReleaseLeaseAsync(
        string leaseToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        using HttpRequestMessage message = new(HttpMethod.Delete, "api/v1/operator/lease");
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public Task<OperatorHandoffSummary?> GetOperatorHandoffAsync(
        CancellationToken cancellationToken = default) =>
        GetOptionalAsync<OperatorHandoffSummary>("api/v1/operator/handoff", cancellationToken);

    public async Task<OperatorHandoffTicket> RequestOperatorHandoffAsync(
        RequestOperatorHandoffRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using HttpResponseMessage response = await _httpClient.PostAsJsonAsync(
                "api/v1/operator/handoff",
                request,
                JsonOptions,
                cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<OperatorHandoffTicket>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<OperatorHandoffSummary> ApproveOperatorHandoffAsync(
        string leaseToken,
        ResolveOperatorHandoffRequest request,
        CancellationToken cancellationToken = default) =>
        ResolveOperatorHandoffAsync(
            "api/v1/operator/handoff/approve",
            leaseToken,
            request,
            cancellationToken);

    public Task<OperatorHandoffSummary> DenyOperatorHandoffAsync(
        string leaseToken,
        ResolveOperatorHandoffRequest request,
        CancellationToken cancellationToken = default) =>
        ResolveOperatorHandoffAsync(
            "api/v1/operator/handoff/deny",
            leaseToken,
            request,
            cancellationToken);

    public async Task<OperatorHandoffClaimResponse> ClaimOperatorHandoffAsync(
        string claimToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimToken);
        using HttpRequestMessage request = new(HttpMethod.Post, "api/v1/operator/handoff/claim");
        request.Headers.Add(AgentProtocol.HandoffClaimHeaderName, claimToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<OperatorHandoffClaimResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<AgentStatusResponse> ConnectRadioAsync(
        string leaseToken,
        CancellationToken cancellationToken = default) =>
        PostControlAsync("api/v1/radio/connect", leaseToken, cancellationToken);

    public Task<AgentStatusResponse> RefreshRadioAsync(
        string leaseToken,
        CancellationToken cancellationToken = default) =>
        PostControlAsync("api/v1/radio/refresh", leaseToken, cancellationToken);

    public async Task<AgentStatusResponse> ConfigureReceiveAsync(
        string leaseToken,
        ConfigureReceiveRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(HttpMethod.Post, "api/v1/radio/receive/configure")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<AgentStatusResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AgentStatusResponse> StartReceiveAsync(
        ConfigureReceiveRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using HttpResponseMessage response = await _httpClient.PostAsJsonAsync(
                "api/v1/radio/receive/start",
                request,
                JsonOptions,
                cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<AgentStatusResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<SendCwResponse> SendCwAsync(
        string leaseToken,
        SendCwRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(HttpMethod.Post, "api/v1/radio/cw/send")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<SendCwResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<SendCwResponse> SendQsoRobotCwAsync(
        string leaseToken,
        SendCwRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(HttpMethod.Post, "api/v1/robot/cw/send")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<SendCwResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<AgentStatusResponse> DisconnectRadioAsync(
        string leaseToken,
        CancellationToken cancellationToken = default) =>
        PostControlAsync("api/v1/radio/disconnect", leaseToken, cancellationToken);

    public Task<AgentStatusResponse> StartAudioMonitorAsync(
        string leaseToken,
        CancellationToken cancellationToken = default) =>
        PostControlAsync("api/v1/audio/monitor/start", leaseToken, cancellationToken);

    public Task<AgentStatusResponse> StopAudioMonitorAsync(
        string leaseToken,
        CancellationToken cancellationToken = default) =>
        PostControlAsync("api/v1/audio/monitor/stop", leaseToken, cancellationToken);

    public IAsyncEnumerable<AgentEvent> WatchEventsAsync(CancellationToken cancellationToken = default) =>
        WatchEventsCoreAsync("api/v1/events?features=live-cw", cancellationToken);

    private async IAsyncEnumerable<AgentEvent> WatchEventsCoreAsync(string path,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Accept.ParseAdd("text/event-stream");
        using HttpResponseMessage response = await _eventHttpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using StreamReader reader = new(stream);
        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield break;
            }

            if (!line.StartsWith("data: ", StringComparison.Ordinal))
            {
                continue;
            }

            AgentEvent? agentEvent = JsonSerializer.Deserialize<AgentEvent>(line[6..], JsonOptions);
            if (agentEvent is not null)
            {
                yield return agentEvent;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task<T> GetRequiredAsync<T>(string path, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _httpClient.GetAsync(path, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<AgentStationProfilesResponse> SendStationProfileAsync<TBody>(
        HttpMethod method,
        string path,
        string leaseToken,
        TBody? body,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        using HttpRequestMessage message = new(method, path);
        if (body is not null)
        {
            message.Content = JsonContent.Create(body, options: JsonOptions);
        }
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<AgentStationProfilesResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    private static string EscapeProfileId(string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        return Uri.EscapeDataString(profileId.Trim());
    }

    private async Task<T?> GetOptionalAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        using HttpResponseMessage response = await _httpClient.GetAsync(path, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        string json = await response.Content.ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<T>(json, JsonOptions);
    }

    private async Task<OperatorHandoffSummary> ResolveOperatorHandoffAsync(
        string path,
        string leaseToken,
        ResolveOperatorHandoffRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        using HttpRequestMessage message = new(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<OperatorHandoffSummary>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<AgentStatusResponse> PostControlAsync(
        string path,
        string leaseToken,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        using HttpRequestMessage request = new(HttpMethod.Post, path);
        request.Headers.Add(AgentProtocol.LeaseHeaderName, leaseToken);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<AgentStatusResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<T> ReadRequiredAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        T? value = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        return value ?? throw new InvalidDataException("Agent returned an empty JSON response.");
    }

    public static string? GetErrorCode(HttpRequestException exception) => exception.Data[ErrorCodeKey] as string;

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string message = $"Agent request failed ({(int)response.StatusCode}).";
        string? code = null;
        try
        {
            await using Stream stream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            using JsonDocument document = await JsonDocument
                .ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                (document.RootElement.TryGetProperty("error", out JsonElement error) ||
                    document.RootElement.TryGetProperty("Error", out error)) &&
                error.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(error.GetString()))
            {
                message = error.GetString()!;
            }

            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("code", out JsonElement codeElement) &&
                codeElement.ValueKind == JsonValueKind.String)
            {
                code = codeElement.GetString();
            }
        }
        catch (JsonException)
        {
            // An error response may not be JSON; retain a safe generic message in that case.
        }
        catch (IOException)
        {
            // The response body could not be read; the HTTP status remains available to the caller.
        }

        HttpRequestException exception = new(message, inner: null, response.StatusCode);
        if (code is not null) exception.Data[ErrorCodeKey] = code;
        throw exception;
    }

    private static Uri NormalizeBaseAddress(Uri value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!value.IsAbsoluteUri ||
            (!value.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                !value.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Agent base address must be an absolute HTTP(S) URI.", nameof(value));
        }

        return value.AbsoluteUri.EndsWith('/')
            ? value
            : new Uri(value.AbsoluteUri + '/', UriKind.Absolute);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
