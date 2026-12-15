namespace CWCopilot.Contracts;

public enum StationSessionRunState
{
    Idle,
    Starting,
    Running,
    Pausing,
    Paused,
    Completed,
    Faulted
}

public sealed record StationSessionExchange(
    long Sequence,
    DateTimeOffset TimestampUtc,
    bool IsReceived,
    string Text,
    bool Confirmed,
    long FrequencyHz);

public sealed record StationSessionExpectation(bool IsReceived, string Text);

/// <summary>Единое состояние станции; наблюдатель получает тот же снимок, что оператор.</summary>
public sealed record StationSessionSnapshot(
    string StationProfileId,
    long Revision,
    AgentRunMode Mode,
    StationSessionRunState RunState,
    string Phase,
    string Stage,
    string? RemoteCallsign,
    string DraftText,
    string? ReceivedRst,
    string? SentRst,
    DateTimeOffset? QsoStartedAtUtc,
    DateTimeOffset? DeadlineUtc,
    bool Logged,
    IReadOnlyList<StationSessionExchange> History,
    IReadOnlyList<StationSessionExpectation> Expectations,
    string? ErrorCode = null,
    DateTimeOffset ServerTimeUtc = default,
    StationAutomationSettings? Automation = null,
    DateTimeOffset? StageStartedAtUtc = null,
    int CqCallsSent = 0,
    int CqCycleNumber = 1,
    string? StageDetail = null,
    DateTimeOffset? TransmitStartedAtUtc = null,
    string? TransmitText = null,
    IReadOnlyList<StationAutomationDecision>? Decisions = null,
    int AutomaticTransmitAttempts = 0,
    int AiRequestsUsed = 0,
    int? AiRequestsRemaining = null,
    string? AiConversationStyle = null);

public sealed record StationAutomationSettings(
    long FrequencyHz,
    int RfPowerLevel = AgentProtocol.DefaultRfPowerLevel,
    int WordsPerMinute = 20,
    int SessionDurationSeconds = 3600,
    bool InitiateCq = false,
    int MaximumCqCalls = 3,
    int ListenBeforeTransmitSeconds = 60,
    int ReplyWaitSeconds = 25,
    int ListenBetweenCqCyclesSeconds = 300,
    int MaximumTotalTransmissions = AgentProtocol.MaximumCqRobotTransmissionsPerSession,
    bool ContinueAfterCompletedQso = true,
    bool HumanizedTiming = false,
    int TimingSeed = 0,
    int WorkedBeforeWindowHours = 24,
    int ExchangeTimeoutSeconds = 40,
    int ClosingTimeoutSeconds = 30,
    int MaximumPhaseRetries = 2,
    int CooldownSeconds = 15,
    int MaximumAiMessages = 3,
    int MaximumAiHistoryTurns = 6,
    string? RemoteCallsign = null,
    StationAutomationSchedule? Schedule = null,
    StationCorrespondentRules? Correspondents = null);

public sealed record StartStationSessionRequest(
    long ExpectedRevision,
    AgentRunMode Mode,
    StationAutomationSettings Settings,
    bool ConfirmAutomaticTransmit);

public sealed record UpdateStationSessionRequest(
    long ExpectedRevision,
    AgentRunMode Mode,
    string? DraftText = null,
    bool PrepareCq = false,
    bool ResetQso = false,
    long? SelectedReceiveSequence = null,
    StationAutomationSettings? Automation = null);

public sealed record PauseStationSessionRequest(bool AfterCurrentQso = false);

public sealed record RecoverStationSessionRequest(long ExpectedRevision);
