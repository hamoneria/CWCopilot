namespace CWCopilot.Contracts;

public sealed record AgentRadioStatus(
    string? Model,
    AgentDeviceConnectionState ConnectionState,
    long? FrequencyHz,
    string? Mode,
    bool IsTransmitting,
    bool TransmitInterlockEnabled,
    string? LastError)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SplitMode { get; init; }
}
