namespace CWCopilot.Contracts;

public sealed record AgentAudioStatus(
    AgentDeviceConnectionState ConnectionState,
    string? InputDisplayName,
    bool IsMonitoring,
    string? LastError,
    double? SignalRmsDbfs = null,
    double? SignalPeakDbfs = null);
