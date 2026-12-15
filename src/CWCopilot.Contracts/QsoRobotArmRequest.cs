namespace CWCopilot.Contracts;

public sealed record QsoRobotArmRequest(
    string Confirmation,
    long FrequencyHz,
    int RfPowerLevel,
    int WordsPerMinute,
    int DurationSeconds,
    int MaximumMessages);
