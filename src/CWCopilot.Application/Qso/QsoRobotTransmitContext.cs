namespace CWCopilot.Application.Qso;

public sealed record QsoRobotTransmitContext(
    DateTimeOffset EvaluatedAtUtc,
    long FrequencyHz,
    int RfPowerLevel,
    int MessageCharacters,
    TimeSpan EstimatedDuration,
    int AttemptsAlreadyMade,
    TimeSpan SessionElapsed,
    bool OperatorProfileConfigured,
    bool RadioReady,
    bool ReceivePipelineHealthy,
    bool StopRequested);
