namespace CWCopilot.Contracts;

public sealed record AgentSettingsResponse(
    AgentOperatorProfile? Operator,
    AgentHardwareSettings Hardware,
    string StationProfileId = "default",
    string StationProfileName = "Primary station",
    string RadioModelId = "icom-ic7100",
    string? ServerId = null,
    bool IsTraining = false);
