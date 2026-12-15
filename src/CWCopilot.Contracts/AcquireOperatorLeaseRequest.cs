namespace CWCopilot.Contracts;

public sealed record AcquireOperatorLeaseRequest(
    string ClientName,
    int RequestedDurationSeconds = 30);
