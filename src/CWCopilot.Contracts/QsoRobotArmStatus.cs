namespace CWCopilot.Contracts;

public sealed record QsoRobotArmStatus(
    bool CapabilityEnabled,
    bool IsArmed,
    DateTimeOffset? ExpiresAtUtc,
    long? FrequencyHz,
    int? RfPowerLevel,
    int? WordsPerMinute,
    int RemainingMessages);
