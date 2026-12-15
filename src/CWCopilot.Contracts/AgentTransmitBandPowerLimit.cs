namespace CWCopilot.Contracts;

public sealed record AgentTransmitBandPowerLimit(
    string BandName,
    int MaximumRfPowerLevel);
