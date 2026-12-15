using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using CWCopilot.SimulatorHost;

namespace CWCopilot.VirtualAgent;

public sealed class VirtualEtherAgentService : BackgroundService
{
    private readonly VirtualAgentOptions _options;
    private readonly SimulatorState _state;
    private readonly HttpClient _http;
    private readonly Channel<VirtualAgentTransmissionEvent> _transmissionEvents =
        Channel.CreateUnbounded<VirtualAgentTransmissionEvent>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
    private readonly ConcurrentDictionary<Guid, string> _etherTransmissionIds = new();
    private readonly string _instanceId = Guid.NewGuid().ToString("N");
    private long _deliverySequence;

    public VirtualEtherAgentService(
        VirtualAgentOptions options,
        SimulatorState state,
        HttpClient http)
    {
        _options = options;
        _state = state;
        _http = http;
        _http.BaseAddress = options.EtherUri;
        _state.VirtualTransmissionChanged += OnVirtualTransmissionChanged;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.WhenAll(
                RegisterLoopAsync(stoppingToken),
                DeliveryLoopAsync(stoppingToken),
                TransmissionLoopAsync(stoppingToken))
            .ConfigureAwait(false);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _state.VirtualTransmissionChanged -= OnVirtualTransmissionChanged;
        try
        {
            await _http.PostAsync(
                    $"/ether/v1/stations/{Uri.EscapeDataString(_options.StationId)}/stop",
                    content: null,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // Local Agent STOP already restored RX; the Ether may be unavailable.
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Host shutdown deadline elapsed.
        }
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RegisterLoopAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(1));
        do
        {
            try
            {
                VirtualStationRegistration registration =
                    _state.GetVirtualStationRegistration(_options.StationId) with
                    {
                        InstanceId = _instanceId
                    };
                using HttpResponseMessage response = await _http.PutAsJsonAsync(
                        $"/ether/v1/stations/{Uri.EscapeDataString(_options.StationId)}",
                        registration,
                        JsonOptions,
                        cancellationToken)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
            }
            catch (HttpRequestException)
            {
                // Registration retries continuously; the Agent remains safe and observable.
            }

            try
            {
                await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
        while (!cancellationToken.IsCancellationRequested);
    }

    private async Task DeliveryLoopAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(100));
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                VirtualEtherDeliveriesResponse? response = await _http.GetFromJsonAsync<
                        VirtualEtherDeliveriesResponse>(
                        $"/ether/v1/stations/{Uri.EscapeDataString(_options.StationId)}/deliveries?after={_deliverySequence}",
                        JsonOptions,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (response is not null)
                {
                    foreach (VirtualEtherDelivery delivery in response.Deliveries)
                    {
                        _state.ReceiveEtherDelivery(delivery);
                        _deliverySequence = Math.Max(_deliverySequence, delivery.Sequence);
                    }
                    _state.ObserveEtherSignals(response.OnAirSignals ?? []);
                }
            }
            catch (HttpRequestException)
            {
                // Registration and delivery resume when the Ether becomes available.
            }

            try
            {
                await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task TransmissionLoopAsync(CancellationToken cancellationToken)
    {
        await foreach (VirtualAgentTransmissionEvent activity in _transmissionEvents.Reader
            .ReadAllAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            try
            {
                if (activity.Started)
                {
                    using HttpResponseMessage response = await _http.PostAsJsonAsync(
                            "/ether/v1/transmissions",
                            new VirtualTransmissionStartRequest(
                                _options.StationId,
                                activity.Text,
                                activity.WordsPerMinute,
                                activity.FrequencyHz,
                                activity.Mode,
                                activity.PlannedDuration.TotalSeconds),
                            JsonOptions,
                            cancellationToken)
                        .ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    VirtualTransmissionStartResponse? started =
                        await response.Content.ReadFromJsonAsync<
                                VirtualTransmissionStartResponse>(
                                JsonOptions,
                                cancellationToken)
                            .ConfigureAwait(false);
                    if (started is not null)
                    {
                        _etherTransmissionIds[activity.LocalTransmissionId] =
                            started.TransmissionId;
                    }
                }
                else if (_etherTransmissionIds.TryRemove(
                             activity.LocalTransmissionId,
                             out string? transmissionId))
                {
                    using HttpResponseMessage response = await _http.PostAsJsonAsync(
                            $"/ether/v1/transmissions/{Uri.EscapeDataString(transmissionId)}/finish",
                            new VirtualTransmissionFinishRequest(activity.Completed),
                            JsonOptions,
                            cancellationToken)
                        .ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                }
            }
            catch (HttpRequestException)
            {
                // A network failure cannot leave the local Agent in TX.
            }
        }
    }

    private void OnVirtualTransmissionChanged(VirtualAgentTransmissionEvent activity) =>
        _transmissionEvents.Writer.TryWrite(activity);

    private static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
