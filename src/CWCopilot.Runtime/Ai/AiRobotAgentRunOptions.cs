using CWCopilot.Contracts;

namespace CWCopilot.Runtime.Ai;

public sealed record AiRobotAgentRunOptions(
    long FrequencyHz,
    string? RemoteCallsign = null,
    int RfPowerLevel = AgentProtocol.DefaultRfPowerLevel,
    int WordsPerMinute = 20,
    int SessionDurationSeconds = 180,
    int MaximumMessages = 3,
    int MaximumHistoryTurns = 6,
    string? ExistingLeaseToken = null,
    bool HumanizedTiming = false,
    int TimingSeed = 0,
    bool InitiateCq = false,
    int MaximumCqCalls = 3,
    int ListenBeforeTransmitSeconds = 60,
    int ReplyWaitSeconds = 25,
    int ListenBetweenCqCyclesSeconds = 300,
    int WorkedBeforeWindowHours =
        CWCopilot.Runtime.Qso.WorkedBeforePolicy.DefaultPersistedWindowHours,
    int CooldownSeconds = 15,
    IReadOnlyList<CWCopilot.AI.AiConversationTurn>? InitialHistory = null,
    string? PendingReceivedText = null,
    RepeatQsoScope RepeatScope = RepeatQsoScope.SameBand);
