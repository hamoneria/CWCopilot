using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public interface IAgentApiClient
{
    Task<AgentCwReceptionSettings> GetCwReceptionSettingsAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<AgentCwReceptionSettings>(new NotSupportedException());

    Task<AgentCwReceptionSettings> ConfigureCwReceptionAsync(string leaseToken, AgentCwReceptionSettings settings,
        CancellationToken cancellationToken = default) =>
        Task.FromException<AgentCwReceptionSettings>(new NotSupportedException());

    Task<AgentHealthResponse> GetHealthAsync(CancellationToken cancellationToken = default);

    Task<AgentStatusResponse> GetStatusAsync(CancellationToken cancellationToken = default);

    Task<AgentSettingsResponse> GetSettingsAsync(CancellationToken cancellationToken = default);

    Task<AgentStationProfilesResponse> GetStationProfilesAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromException<AgentStationProfilesResponse>(new NotSupportedException());

    Task<AgentStationProfilesResponse> ApplyStationProfilesAsync(
        string leaseToken,
        ApplyAgentStationProfilesRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<AgentStationProfilesResponse>(new NotSupportedException());

    Task<AgentStationProfilesResponse> CreateStationProfileAsync(
        string leaseToken,
        CreateAgentStationProfileRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<AgentStationProfilesResponse>(new NotSupportedException());

    Task<AgentStationProfilesResponse> UpdateStationProfileAsync(
        string leaseToken,
        string profileId,
        UpdateAgentStationProfileRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<AgentStationProfilesResponse>(new NotSupportedException());

    Task<AgentStationProfilesResponse> DeleteStationProfileAsync(
        string leaseToken,
        string profileId,
        CancellationToken cancellationToken = default) =>
        Task.FromException<AgentStationProfilesResponse>(new NotSupportedException());

    Task<AgentStationProfilesResponse> ActivateStationProfileAsync(
        string leaseToken,
        string profileId,
        CancellationToken cancellationToken = default) =>
        Task.FromException<AgentStationProfilesResponse>(new NotSupportedException());

    Task<AgentHardwareDiscoveryResponse> GetHardwareDiscoveryAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromException<AgentHardwareDiscoveryResponse>(new NotSupportedException());

    Task<AgentLogbookResponse> GetLogbookAsync(
        int limit = 100,
        CancellationToken cancellationToken = default);

    Task<AgentLogbookEntry> AppendQsoLogAsync(
        string leaseToken,
        AppendQsoLogRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkedBeforeResponse> CheckWorkedBeforeAsync(
        CheckWorkedBeforeRequest request,
        string? leaseToken = null,
        CancellationToken cancellationToken = default) =>
        Task.FromException<WorkedBeforeResponse>(new NotSupportedException());

    Task<AgentDiagnosticsResponse> GetDiagnosticsAsync(
        int limit = 20,
        CancellationToken cancellationToken = default);

    Task<AgentOperatorProfile> UpdateOperatorProfileAsync(
        string leaseToken,
        UpdateOperatorProfileRequest request,
        CancellationToken cancellationToken = default);

    Task<AgentHardwareSettings> UpdateTransmitBandsAsync(
        string leaseToken,
        UpdateTransmitBandsRequest request,
        CancellationToken cancellationToken = default);

    Task<AgentHardwareSettings> UpdateHardwareProfileAsync(
        string leaseToken,
        UpdateHardwareProfileRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<AgentHardwareSettings>(new NotSupportedException());

    Task<StopResponse> StopAsync(CancellationToken cancellationToken = default);

    Task<QsoRobotArmStatus> GetQsoRobotArmStatusAsync(
        CancellationToken cancellationToken = default);

    Task<QsoRobotArmStatus> ArmQsoRobotAsync(
        string leaseToken,
        QsoRobotArmRequest request,
        CancellationToken cancellationToken = default);

    Task<QsoRobotArmStatus> DisarmQsoRobotAsync(
        string leaseToken,
        CancellationToken cancellationToken = default);

    Task<OperatorLeaseResponse> AcquireLeaseAsync(
        AcquireOperatorLeaseRequest request,
        CancellationToken cancellationToken = default);

    Task<OperatorLeaseResponse> RenewLeaseAsync(
        string leaseToken,
        RenewOperatorLeaseRequest request,
        CancellationToken cancellationToken = default);

    Task ReleaseLeaseAsync(
        string leaseToken,
        CancellationToken cancellationToken = default);

    Task<OperatorHandoffSummary?> GetOperatorHandoffAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromException<OperatorHandoffSummary?>(new NotSupportedException());

    Task<OperatorHandoffTicket> RequestOperatorHandoffAsync(
        RequestOperatorHandoffRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<OperatorHandoffTicket>(new NotSupportedException());

    Task<OperatorHandoffSummary> ApproveOperatorHandoffAsync(
        string leaseToken,
        ResolveOperatorHandoffRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<OperatorHandoffSummary>(new NotSupportedException());

    Task<OperatorHandoffSummary> DenyOperatorHandoffAsync(
        string leaseToken,
        ResolveOperatorHandoffRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<OperatorHandoffSummary>(new NotSupportedException());

    Task<OperatorHandoffClaimResponse> ClaimOperatorHandoffAsync(
        string claimToken,
        CancellationToken cancellationToken = default) =>
        Task.FromException<OperatorHandoffClaimResponse>(new NotSupportedException());

    Task<AgentStatusResponse> ConnectRadioAsync(
        string leaseToken,
        CancellationToken cancellationToken = default);

    Task<AgentStatusResponse> RefreshRadioAsync(
        string leaseToken,
        CancellationToken cancellationToken = default);

    Task<AgentStatusResponse> ConfigureReceiveAsync(
        string leaseToken,
        ConfigureReceiveRequest request,
        CancellationToken cancellationToken = default);

    Task<AgentStatusResponse> StartReceiveAsync(
        ConfigureReceiveRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<AgentStatusResponse>(new NotSupportedException());

    Task<SendCwResponse> SendCwAsync(
        string leaseToken,
        SendCwRequest request,
        CancellationToken cancellationToken = default);

    Task<SendCwResponse> SendQsoRobotCwAsync(
        string leaseToken,
        SendCwRequest request,
        CancellationToken cancellationToken = default);

    Task<AgentStatusResponse> DisconnectRadioAsync(
        string leaseToken,
        CancellationToken cancellationToken = default);

    Task<AgentStatusResponse> StartAudioMonitorAsync(
        string leaseToken,
        CancellationToken cancellationToken = default);

    Task<AgentStatusResponse> StopAudioMonitorAsync(
        string leaseToken,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<AgentEvent> WatchEventsAsync(CancellationToken cancellationToken = default);
}
