using CWCopilot.Domain.Qso;

namespace CWCopilot.Runtime.Qso;

public sealed record QsoRobotAgentRunResult(
    bool Completed,
    string Outcome,
    QsoPhase FinalPhase,
    IReadOnlyList<QsoRobotAgentAuditEvent> Audit);
