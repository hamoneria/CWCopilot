using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public sealed class SimulationHttpControlClient
    : ISimulationControlClient
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private readonly HttpClient _httpClient;

    public SimulationHttpControlClient(
        HttpClient httpClient,
        Uri? baseAddress = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        if (baseAddress is not null)
        {
            if (!baseAddress.IsAbsoluteUri ||
                (!baseAddress.Scheme.Equals(
                    Uri.UriSchemeHttp,
                    StringComparison.OrdinalIgnoreCase) &&
                 !baseAddress.Scheme.Equals(
                    Uri.UriSchemeHttps,
                    StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException(
                    "Simulator base address must be an absolute HTTP(S) URI.",
                    nameof(baseAddress));
            }
            _httpClient.BaseAddress = baseAddress.AbsoluteUri.EndsWith('/')
                ? baseAddress
                : new Uri(baseAddress.AbsoluteUri + '/', UriKind.Absolute);
        }
    }

    public Task<SimulationControlState> GetStateAsync(
        CancellationToken cancellationToken = default) =>
        GetRequiredAsync<SimulationControlState>(
            "simulation/state",
            cancellationToken);

    public Task<AgentEvent> InjectAsync(
        SimulationInjectRequest request,
        CancellationToken cancellationToken = default) =>
        PostRequiredAsync<SimulationInjectRequest, AgentEvent>(
            "simulation/rx",
            request,
            cancellationToken);

    public Task<AgentEvent> StartScenarioAsync(
        SimulationStartRequest request,
        CancellationToken cancellationToken = default) =>
        PostRequiredAsync<SimulationStartRequest, AgentEvent>(
            "simulation/scenario/start",
            request,
            cancellationToken);

    public Task<SimulationControlState> PauseAsync(
        CancellationToken cancellationToken = default) =>
        PostRequiredAsync<SimulationControlState>(
            "simulation/scenario/pause",
            cancellationToken);

    public Task<SimulationControlState> ResumeAsync(
        CancellationToken cancellationToken = default) =>
        PostRequiredAsync<SimulationControlState>(
            "simulation/scenario/resume",
            cancellationToken);

    public Task<AgentEvent> StepAsync(
        CancellationToken cancellationToken = default) =>
        PostRequiredAsync<AgentEvent>(
            "simulation/scenario/step",
            cancellationToken);

    public Task<SimulationControlState> StopAsync(
        CancellationToken cancellationToken = default) =>
        PostRequiredAsync<SimulationControlState>(
            "simulation/scenario/stop",
            cancellationToken);

    public Task<SimulationControlState> ResetAsync(
        CancellationToken cancellationToken = default) =>
        PostRequiredAsync<SimulationControlState>(
            "simulation/reset",
            cancellationToken);

    public Task<SimulationControlState> SetTimeScaleAsync(
        double timeScale,
        CancellationToken cancellationToken = default) =>
        PutRequiredAsync<object, SimulationControlState>(
            "simulation/timing",
            new { TimeScale = timeScale },
            cancellationToken);

    private async Task<T> GetRequiredAsync<T>(
        string path,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _httpClient
            .GetAsync(path, cancellationToken)
            .ConfigureAwait(false);
        return await ReadRequiredAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<TResponse> PostRequiredAsync<TRequest, TResponse>(
        string path,
        TRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using HttpResponseMessage response = await _httpClient
            .PostAsJsonAsync(path, request, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        return await ReadRequiredAsync<TResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<T> PostRequiredAsync<T>(
        string path,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _httpClient
            .PostAsync(path, content: null, cancellationToken)
            .ConfigureAwait(false);
        return await ReadRequiredAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<TResponse> PutRequiredAsync<TRequest, TResponse>(
        string path,
        TRequest request,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage message = new(HttpMethod.Put, path)
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        using HttpResponseMessage response = await _httpClient
            .SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        return await ReadRequiredAsync<TResponse>(response, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<T> ReadRequiredAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            string error = $"Simulator request failed ({(int)response.StatusCode}).";
            try
            {
                using JsonDocument document = await JsonDocument.ParseAsync(
                        await response.Content
                            .ReadAsStreamAsync(cancellationToken)
                            .ConfigureAwait(false),
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                if (document.RootElement.TryGetProperty(
                        "error",
                        out JsonElement value) &&
                    value.ValueKind == JsonValueKind.String)
                {
                    error = value.GetString() ?? error;
                }
            }
            catch (JsonException)
            {
                // Keep the status-only error for malformed responses.
            }
            throw new HttpRequestException(error, null, response.StatusCode);
        }

        T? result = await response.Content
            .ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        return result ?? throw new InvalidDataException(
            "Simulator returned an empty JSON response.");
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
