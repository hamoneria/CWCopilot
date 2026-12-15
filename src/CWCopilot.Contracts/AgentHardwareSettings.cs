namespace CWCopilot.Contracts;

public sealed record AgentHardwareSettings(
    string? RadioModel,
    string? PortName,
    int BaudRate,
    string? AudioInputDisplayName,
    bool HasSavedAudioInput,
    IReadOnlyList<string>? AllowedTransmitBands = null,
    IReadOnlyList<AgentTransmitBandPowerLimit>? TransmitBandPowerLimits = null,
    bool SupportsHumanizedCwTiming = false,
    string? CwAudioOutputDisplayName = null,
    int CwAudioOutputLevelPercent = 10);
