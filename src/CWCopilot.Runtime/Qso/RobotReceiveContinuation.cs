using CWCopilot.Agent.Client;
using CWCopilot.Contracts;

namespace CWCopilot.Runtime.Qso;

internal static class RobotReceiveContinuation
{
    public static bool IsSafeReceive(AgentStatusResponse status) =>
        status.Activity is not (AgentActivity.Faulted or AgentActivity.Stopping) &&
        status.Radio.ConnectionState == AgentDeviceConnectionState.Connected &&
        !status.Radio.IsTransmitting;

    public static bool IsMonitoring(AgentStatusResponse status) =>
        IsSafeReceive(status) &&
        status.Audio.ConnectionState == AgentDeviceConnectionState.Connected &&
        status.Audio.IsMonitoring;

    public static async Task<AgentStatusResponse> PrepareAsync(IAgentApiClient agent, string leaseToken,
        long frequencyHz, bool requireContinuousReceive, CancellationToken token)
    {
        if (requireContinuousReceive)
        {
            // Повторная настройка приёмника сбрасывает декодер и прерывает текущий обмен.
            AgentStatusResponse current = await agent.RefreshRadioAsync(leaseToken, token).ConfigureAwait(false);
            if (!IsMonitoring(current) || current.Radio.FrequencyHz != frequencyHz ||
                !string.Equals(current.Radio.Mode, nameof(AgentRadioMode.Cw), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Приём текущего QSO не подтверждён.");
            return current;
        }

        EnsureConnected(await agent.ConnectRadioAsync(leaseToken, token).ConfigureAwait(false));
        EnsureConnected(await agent.ConfigureReceiveAsync(leaseToken,
            new ConfigureReceiveRequest(frequencyHz, AgentRadioMode.Cw, Filter: 1, SquelchLevel: 0), token).ConfigureAwait(false));
        return await agent.StartAudioMonitorAsync(leaseToken, token).ConfigureAwait(false);
    }

    private static void EnsureConnected(AgentStatusResponse status)
    {
        if (status.Radio.ConnectionState != AgentDeviceConnectionState.Connected)
        {
            throw new InvalidOperationException(
                status.Radio.LastError ?? "The radio is not connected.");
        }
    }

    public static async Task<bool> ConfirmAsync(IAgentApiClient agent, string leaseToken,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AgentStatusResponse status = await agent.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSafeReceive(status)) return false;
        if (IsMonitoring(status)) return true;

        // Современный сервер сам сохраняет приём через TX. Старый сервер может
        // требовать запуска аудио; endpoint проверяет lease, отозванную при STOP.
        AgentStatusResponse resumed = await agent.StartAudioMonitorAsync(leaseToken, cancellationToken).ConfigureAwait(false);
        return IsMonitoring(resumed);
    }
}
