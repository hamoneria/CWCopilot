using CWCopilot.Domain.Qso;

namespace CWCopilot.Runtime.Qso;

public sealed record QsoRobotAgentAuditEvent(
    int Sequence,
    QsoSuggestionKind SuggestionKind,
    int CharacterCount,
    double EstimatedDurationSeconds,
    string PolicyDecision,
    bool AgentAccepted,
    bool RadioStateRestored,
    long? FrequencyHz = null);
