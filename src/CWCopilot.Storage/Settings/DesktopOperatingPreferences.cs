using CWCopilot.Domain.Radio;

namespace CWCopilot.Storage.Settings;

public sealed record DesktopOperatingPreferences
{
    public string LastBandName { get; init; } = "2 m";

    public int WordsPerMinute { get; init; } = 20;

    public bool UseHumanizedCwTiming { get; init; }

    public int WorkedBeforeWindowHours { get; init; } = 24;

    public int RobotExchangeTimeoutSeconds { get; init; } = 40;

    public int RobotClosingTimeoutSeconds { get; init; } = 30;

    public int RobotMaximumPhaseRetries { get; init; } = 2;

    public int RobotCooldownSeconds { get; init; } = 15;

    public Dictionary<string, DesktopBandOperatingPreferences> Bands { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);
}

public sealed record DesktopBandOperatingPreferences(
    long FrequencyHz,
    RadioMode Mode,
    int SquelchLevel,
    int RfPowerLevel);
