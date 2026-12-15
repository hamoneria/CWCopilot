namespace CWCopilot.Contracts;

public sealed record AgentHardwareDiscoveryResponse(
    IReadOnlyList<string> SerialPorts,
    IReadOnlyList<AgentAudioInputOption> AudioInputs,
    string? SavedPortName,
    int SavedBaudRate,
    string? SavedAudioInputId,
    IReadOnlyList<AgentAudioInputOption>? CwAudioOutputs = null,
    string? SavedCwAudioOutputId = null,
    int SavedCwAudioOutputLevelPercent = 10);
