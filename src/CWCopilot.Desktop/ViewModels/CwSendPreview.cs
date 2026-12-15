namespace CWCopilot.Desktop.ViewModels;

public sealed record CwSendPreview(
    string Text,
    long FrequencyHz,
    int WordsPerMinute,
    int RfPowerLevel,
    TimeSpan EstimatedDuration,
    bool HumanizedTiming = false,
    int TimingSeed = 0);
