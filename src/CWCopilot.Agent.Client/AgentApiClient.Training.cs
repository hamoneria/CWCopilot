using System.Net.Http.Json;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public interface IAgentTrainingClient
{
    Task<TrainingRoomStatus> GetTrainingRoomAsync(CancellationToken cancellationToken = default);
    Task<TrainingHardwareFaults> GetTrainingFaultsAsync(CancellationToken cancellationToken = default);
    Task ConfigureTrainingConditionsAsync(TrainingConditions conditions, CancellationToken cancellationToken = default);
    Task<TrainingScenarioReceipt> StartTrainingScenarioAsync(TrainingScenarioRequest request, CancellationToken cancellationToken = default);
    Task StopTrainingScenarioAsync(CancellationToken cancellationToken = default);
    Task StopTrainingTransmissionAsync(string stationId, CancellationToken cancellationToken = default);
    Task StartTrainingTransmissionAsync(TrainingTransmission transmission, CancellationToken cancellationToken = default);
    Task ConfigureTrainingFaultsAsync(TrainingHardwareFaults faults, CancellationToken cancellationToken = default);
}

public sealed partial class AgentApiClient : IAgentTrainingClient
{
    // Тот же настроенный транспорт: включая пароль, экземпляр клиента и совместимость RustDesk.
    public Task<TrainingRoomStatus> GetTrainingRoomAsync(CancellationToken cancellationToken = default) =>
        GetRequiredAsync<TrainingRoomStatus>("training/v1/room", cancellationToken);

    public Task<TrainingHardwareFaults> GetTrainingFaultsAsync(CancellationToken cancellationToken = default) =>
        GetRequiredAsync<TrainingHardwareFaults>("training/v1/faults", cancellationToken);

    public Task ConfigureTrainingConditionsAsync(TrainingConditions conditions, CancellationToken cancellationToken = default) =>
        SendTrainingAsync(HttpMethod.Put, "training/v1/conditions", conditions, cancellationToken);

    public async Task<TrainingScenarioReceipt> StartTrainingScenarioAsync(TrainingScenarioRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using HttpResponseMessage response = await _httpClient.PostAsJsonAsync(
            "training/v1/scenarios", request, JsonOptions, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<TrainingScenarioReceipt>(response, cancellationToken).ConfigureAwait(false);
    }

    public Task StopTrainingScenarioAsync(CancellationToken cancellationToken = default) =>
        SendTrainingAsync<object>(HttpMethod.Delete, "training/v1/scenarios", null, cancellationToken);

    public Task StopTrainingTransmissionAsync(string stationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationId);
        return SendTrainingAsync<object>(HttpMethod.Delete,
            $"training/v1/transmissions/{Uri.EscapeDataString(stationId)}", null, cancellationToken);
    }

    public Task StartTrainingTransmissionAsync(TrainingTransmission transmission, CancellationToken cancellationToken = default) =>
        SendTrainingAsync(HttpMethod.Post, "training/v1/transmissions", transmission, cancellationToken);

    public Task ConfigureTrainingFaultsAsync(TrainingHardwareFaults faults, CancellationToken cancellationToken = default) =>
        SendTrainingAsync(HttpMethod.Put, "training/v1/faults", faults, cancellationToken);

    private async Task SendTrainingAsync<T>(HttpMethod method, string path, T? body, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(method, path)
        { Content = body is null ? null : JsonContent.Create(body, options: JsonOptions) };
        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }
}
