using CWCopilot.Contracts;

namespace CWCopilot.Agent;

/// <summary>Подключает только сохранённые устройства, без настройки частоты, запуска QSO и передачи.</summary>
public sealed class PassiveReceiveService(
    AgentStationProfileStore profiles,
    Icom7100AgentRadioSession radio,
    AgentAudioMonitorSession audio,
    AgentRuntimeState runtime,
    OperatorLeaseManager leases,
    AgentAutomationCancellation cancellation,
    AgentEventHub events,
    TimeProvider clock) : BackgroundService
{
    private bool _initial = true;
    private long _generation;
    private bool _paused;
    private long _explicitStops;
    private string? _station;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(5), clock);
        do
        {
            try { await CheckAsync(stoppingToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is IOException or TimeoutException or InvalidOperationException or
                UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException or OperationCanceledException)
            {
                if (stoppingToken.IsCancellationRequested) return;
                events.Publish(AgentEventType.Warning, "Automatic reception unavailable.",
                    runtime.GetSnapshot(leases.GetSummary()).Revision, code: "audio.reconnect_failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    public async Task CheckAsync(CancellationToken token)
    {
        long generation = cancellation.Generation;
        AgentStatusResponse status = runtime.GetSnapshot(leases.GetSummary());
        long stops = audio.ExplicitStops;
        if (generation != _generation || stops != _explicitStops)
        {
            _station = null;
            _explicitStops = stops;
            _generation = generation;
            _paused = true;
            return;
        }
        if (radio.SafeRxUnconfirmed || status.Radio.IsTransmitting ||
            status.Activity is AgentActivity.Stopping or AgentActivity.Transmitting) return;
        if (status.Radio.ConnectionState == AgentDeviceConnectionState.Connected && status.Audio.IsMonitoring)
        {
            _initial = false;
            _paused = false;
            _station ??= (await profiles.GetActiveAsync(token).ConfigureAwait(false)).Id;
            return;
        }
        if (_paused || status.OperatorLease is not null) return;
        if (!_initial && status.Radio.ConnectionState != AgentDeviceConnectionState.Faulted &&
            status.Audio.ConnectionState != AgentDeviceConnectionState.Faulted) return;
        ActiveAgentStationProfile profile = await profiles.GetActiveAsync(token).ConfigureAwait(false);
        if (_station is not null && _station != profile.Id || string.IsNullOrWhiteSpace(profile.Hardware.PortName) ||
            string.IsNullOrWhiteSpace(profile.Hardware.AudioInputId)) return;
        OperatorLeaseResponse lease;
        try { lease = leases.Acquire("RX", 30); }
        catch (OperatorLeaseUnavailableException) { return; }
        try
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            using IDisposable registration = cancellation.Register(deadline, generation);
            CancellationToken active = deadline.Token;
            if ((await profiles.GetActiveAsync(active).ConfigureAwait(false)).Id != profile.Id) return;
            long audioGeneration = await audio.GetStopGenerationAsync(active).ConfigureAwait(false);
            if (audio.ExplicitStops != stops) return;
            if (!radio.IsConnected)
            {
                AgentStatusResponse connected = await radio.ConnectAsync(active).ConfigureAwait(false);
                if (connected.Radio.ConnectionState != AgentDeviceConnectionState.Connected || connected.Radio.IsTransmitting) return;
            }
            if (radio.SafeRxUnconfirmed || !leases.IsOwner(lease.LeaseToken) || audio.ExplicitStops != stops) return;
            active.ThrowIfCancellationRequested();
            AgentStatusResponse ready = await audio.StartAsync(audioGeneration, active).ConfigureAwait(false);
            if (!ready.Audio.IsMonitoring) return;
            _initial = false;
            _station = profile.Id;
            events.Publish(AgentEventType.StatusChanged, "Automatic reception active.", ready.Revision, code: "audio.reconnected");
        }
        finally { leases.Release(lease.LeaseToken); }
    }
}
