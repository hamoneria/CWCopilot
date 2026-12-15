namespace CWCopilot.Domain.Radio;

public sealed record RadioState(
    bool IsConnected,
    RadioFrequency Frequency,
    RadioMode Mode,
    bool IsTransmitting);

