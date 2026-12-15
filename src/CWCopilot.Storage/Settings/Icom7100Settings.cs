namespace CWCopilot.Storage.Settings;

public sealed record Icom7100Settings(
    string? PortName = null,
    int BaudRate = 19_200,
    int? AudioInputIndex = null,
    string? AudioInputId = null,
    string? AudioInputDisplayName = null,
    string? StationCallsign = null,
    long? LastReceiveFrequencyHz = null,
    string? LastReceiveMode = null,
    long? LastTransmitFrequencyHz = null,
    string[]? AllowedTransmitBands = null,
    IReadOnlyDictionary<string, int>? MaximumRfPowerLevelsByBand = null,
    double? CwDecoderToneFrequencyHz = null,
    bool CwDecoderAutomaticTracking = true,
    int CwDecoderMaximumSignals = 3,
    string? CwAudioOutputId = null,
    string? CwAudioOutputDisplayName = null,
    int CwAudioOutputLevelPercent = 10);
