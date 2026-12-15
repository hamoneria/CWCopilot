namespace CWCopilot.Contracts;

public sealed record AgentStationProfileSummary(
    string Id,
    string Name,
    string RadioModelId,
    string RadioModelName,
    bool IsActive,
    string? Callsign,
    bool HardwareConfigured);

public sealed record AgentStationProfilesResponse(
    string ActiveProfileId,
    IReadOnlyList<AgentStationProfileSummary> Profiles);

public sealed record CreateAgentStationProfileRequest(
    string Name,
    string RadioModelId = "icom-ic7100");

public sealed record UpdateAgentStationProfileRequest(
    string Name,
    string RadioModelId);

public sealed record AgentStationProfileDefinition(
    string Id,
    string Name,
    string RadioModelId);

public sealed record ApplyAgentStationProfilesRequest(
    string ActiveProfileId,
    IReadOnlyList<AgentStationProfileDefinition> Profiles);
