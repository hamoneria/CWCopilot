namespace CWCopilot.Contracts;

public sealed record OperatorHandoffTicket(
    string ClaimToken,
    OperatorHandoffSummary Handoff);
