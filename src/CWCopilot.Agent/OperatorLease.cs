namespace CWCopilot.Agent;

internal sealed record OperatorLease(
    string Token,
    string ClientName,
    DateTimeOffset ExpiresAtUtc);
