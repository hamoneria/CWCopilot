namespace CWCopilot.Contracts;

public sealed record OperatorLeaseSummary(
    string ClientName,
    DateTimeOffset ExpiresAtUtc);
