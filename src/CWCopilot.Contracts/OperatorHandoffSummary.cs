namespace CWCopilot.Contracts;

public sealed record OperatorHandoffSummary(
    string RequestId,
    string RequesterClientName,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    OperatorHandoffState State);
