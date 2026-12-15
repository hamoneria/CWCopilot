using CWCopilot.Contracts;

namespace CWCopilot.Agent;

public sealed record AgentEmergencyStopResult(
    bool SafeStateConfirmed,
    StopResponse Response);

public sealed class AgentEmergencyStopService(
    AgentRuntimeState state,
    OperatorLeaseManager leaseManager,
    QsoRobotArmManager armManager,
    AgentEventHub eventHub,
    AgentAudioMonitorSession audioSession,
    Icom7100AgentRadioSession radioSession,
    AgentTransmissionGuard transmissionGuard,
    ILoggerFactory loggerFactory,
    AgentAutomationCancellation? automationCancellation = null)
{
    private readonly object _sync = new();
    private Task<AgentEmergencyStopResult>? _pending;

    public Task<AgentEmergencyStopResult> ExecuteAsync(string source)
    {
        automationCancellation?.Cancel();
        lock (_sync)
            return _pending is { IsCompleted: false } ? _pending : _pending = ExecuteCoreAsync(source);
    }

    private async Task<AgentEmergencyStopResult> ExecuteCoreAsync(string source)
    {
        using IDisposable stopScope = transmissionGuard.BeginStop();
        armManager.Disarm();
        bool stopCommandCompleted = !radioSession.IsConnected && !radioSession.SafeRxUnconfirmed;
        try
        {
            if (!radioSession.IsConnected && radioSession.SafeRxUnconfirmed)
            {
                using CancellationTokenSource connectDeadline = new(TimeSpan.FromSeconds(8));
                await radioSession.ConnectAsync(connectDeadline.Token)
                    .WaitAsync(connectDeadline.Token)
                    .ConfigureAwait(false);
            }
            if (radioSession.IsConnected)
            {
                using CancellationTokenSource stopDeadline = new(TimeSpan.FromSeconds(8));
                await radioSession.RequestStopTransmissionAsync(stopDeadline.Token)
                    .WaitAsync(stopDeadline.Token)
                    .ConfigureAwait(false);
                stopCommandCompleted = true;
            }
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or
            InvalidOperationException or OperationCanceledException or ObjectDisposedException)
        {
            // CAT остаётся доступным для повторного STOP; успех без подтверждения RX не объявляем.
        }
        AgentStatusResponse audioStatus;
        try
        {
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
            audioStatus = await audioSession.StopAsync(deadline.Token)
                .WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException or
            InvalidOperationException or IOException)
        {
            AgentAudioStatus previous = state.GetSnapshot(leaseManager.GetSummary()).Audio;
            audioStatus = state.UpdateAudio(previous with
            {
                ConnectionState = AgentDeviceConnectionState.Faulted,
                LastError = "Audio shutdown was not confirmed. Reconnect the audio device."
            }, leaseManager.GetSummary());
        }
        AgentStatusResponse radioStatus;
        if (!stopCommandCompleted || radioSession.SafeRxUnconfirmed)
        {
            // Сохраняем CAT для повторной попытки STOP и проверки физического RX.
            radioStatus = state.GetSnapshot(leaseManager.GetSummary());
        }
        else try
            {
                using CancellationTokenSource disconnectDeadline = new(TimeSpan.FromSeconds(8));
                radioStatus = await radioSession
                    .DisconnectAsync(disconnectDeadline.Token)
                    .WaitAsync(disconnectDeadline.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is TimeoutException or IOException or
                InvalidOperationException or OperationCanceledException or ObjectDisposedException)
            {
                radioStatus = state.GetSnapshot(leaseManager.GetSummary());
                stopCommandCompleted = false;
            }
        bool audioStopped = !audioStatus.Audio.IsMonitoring &&
            audioStatus.Audio.ConnectionState != AgentDeviceConnectionState.Faulted;
        bool radioReceiveConfirmed = stopCommandCompleted && !radioSession.SafeRxUnconfirmed &&
            !radioStatus.Radio.IsTransmitting;
        bool radioSafe = radioReceiveConfirmed &&
            radioStatus.Radio.ConnectionState != AgentDeviceConnectionState.Faulted;
        bool safeStateConfirmed = audioStopped && radioSafe;
        AgentStatusResponse status = state.RequestStop(
            leaseManager.GetSummary(),
            safeStateConfirmed,
            radioReceiveConfirmed,
            audioStopped);
        ILogger stopAuditLogger = loggerFactory.CreateLogger("CWCopilot.Agent.StopAudit");
        AgentLogMessages.EmergencyStopAudit(
            stopAuditLogger,
            source,
            audioStopped,
            radioSafe,
            safeStateConfirmed);
        eventHub.Publish(
            AgentEventType.StopRequested,
            safeStateConfirmed
                ? "High-priority STOP requested; safe state confirmed."
                : "High-priority STOP requested; safe state was not confirmed.",
            status.Revision);
        return new AgentEmergencyStopResult(
            safeStateConfirmed,
            new StopResponse(
                Accepted: safeStateConfirmed,
                status.Revision,
                status.TimestampUtc));
    }
}
