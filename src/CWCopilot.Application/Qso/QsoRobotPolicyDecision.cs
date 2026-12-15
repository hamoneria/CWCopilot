namespace CWCopilot.Application.Qso;

public sealed record QsoRobotPolicyDecision(
    bool Allowed,
    string Code,
    string Reason,
    DateTimeOffset EvaluatedAtUtc);
