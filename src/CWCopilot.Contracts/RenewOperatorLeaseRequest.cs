namespace CWCopilot.Contracts;

public sealed record RenewOperatorLeaseRequest(int RequestedDurationSeconds = 30);
