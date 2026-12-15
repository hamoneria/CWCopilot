namespace CWCopilot.Application.Qso;

public sealed record QsoRobotSafetyOptions
{
    public bool OperatorEnabled { get; init; }

    public bool AgentAutomaticTransmitCapabilityEnabled { get; init; }

    public int MaximumRfPowerLevel { get; init; } = 13;

    public int MaximumMessageCharacters { get; init; } = 120;

    public TimeSpan MaximumMessageDuration { get; init; } = TimeSpan.FromSeconds(45);

    public int MaximumAttemptsPerQso { get; init; } = 3;

    public TimeSpan MaximumSessionDuration { get; init; } = TimeSpan.FromMinutes(30);

    public TimeOnly? AllowedFromUtc { get; init; }

    public TimeOnly? AllowedUntilUtc { get; init; }
}
