using CWCopilot.Contracts;

namespace CWCopilot.Runtime.Qso;

public sealed record QsoRobotAgentRunOptions(
    long FrequencyHz,
    int RfPowerLevel = AgentProtocol.DefaultRfPowerLevel,
    int WordsPerMinute = 20,
    int SessionDurationSeconds = 3_600,
    bool InitiateCq = false,
    int MaximumCqCalls = 3,
    int ListenBeforeTransmitSeconds = 60,
    int ReplyWaitSeconds = 25,
    int ListenBetweenCqCyclesSeconds = 300,
    int MaximumTotalTransmissions = AgentProtocol.MaximumCqRobotTransmissionsPerSession,
    bool ContinueAfterCompletedQso = false,
    string? ExistingLeaseToken = null,
    bool HumanizedTiming = false,
    int TimingSeed = 0,
    int WorkedBeforeWindowHours = WorkedBeforePolicy.DefaultPersistedWindowHours,
    int ExchangeTimeoutSeconds = 40,
    int ClosingTimeoutSeconds = 30,
    int MaximumPhaseRetries = 2,
    int CooldownSeconds = 15,
    DateTimeOffset? QsoStartedAtUtc = null,
    string? InitialReceiveText = null,
    RepeatQsoScope RepeatScope = RepeatQsoScope.SameBand);
