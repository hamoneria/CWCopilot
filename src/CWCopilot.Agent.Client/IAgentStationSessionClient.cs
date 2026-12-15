using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public interface IAgentStationSessionClient
{
    Task<StationSessionSnapshot> GetStationSessionAsync(CancellationToken cancellationToken = default);
    Task<StationSessionSnapshot> UpdateStationSessionAsync(string leaseToken,
        UpdateStationSessionRequest request, CancellationToken cancellationToken = default);
    Task<StationSessionSnapshot> StartStationSessionAsync(string leaseToken,
        StartStationSessionRequest request, CancellationToken cancellationToken = default);
    Task<StationSessionSnapshot> PauseStationSessionAsync(PauseStationSessionRequest request,
        CancellationToken cancellationToken = default);
    Task<StationSessionSnapshot> RecoverStationSessionAsync(string leaseToken,
        RecoverStationSessionRequest request, CancellationToken cancellationToken = default);
}
