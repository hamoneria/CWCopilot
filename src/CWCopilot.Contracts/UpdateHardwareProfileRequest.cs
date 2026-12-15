namespace CWCopilot.Contracts;

public sealed record UpdateHardwareProfileRequest(
    string PortName,
    int BaudRate,
    string AudioInputId,
    string? CwAudioOutputId = null,
    int? CwAudioOutputLevelPercent = null);
