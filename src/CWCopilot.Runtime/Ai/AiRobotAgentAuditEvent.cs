namespace CWCopilot.Runtime.Ai;

public sealed record AiRobotAgentAuditEvent(
    long Sequence,
    string ProviderId,
    bool ProviderUsesNetwork,
    bool ProviderCalled,
    int ReceivedCharacters,
    int ReplyCharacters,
    int HistoryTurns,
    int SharedFacts,
    string AiDecision,
    int MessageCharacters,
    double EstimatedDurationSeconds,
    string AgentPolicyDecision,
    bool AgentAccepted,
    bool RadioStateRestored,
    long? FrequencyHz = null);
