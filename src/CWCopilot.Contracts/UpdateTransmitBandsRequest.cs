namespace CWCopilot.Contracts;

public sealed record UpdateTransmitBandsRequest(
    IReadOnlyList<string> BandNames,
    IReadOnlyList<AgentTransmitBandPowerLimit>? PowerLimits = null);
