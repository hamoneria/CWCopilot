namespace CWCopilot.Contracts;

public sealed record SendCwRequest(
    string Text,
    int WordsPerMinute,
    long FrequencyHz,
    int RfPowerLevel,
    string Confirmation,
    bool HumanizedTiming = false,
    int TimingSeed = 0,
    bool StationOwnsQsoLogging = false);
