namespace CWCopilot.Contracts;

public sealed record OperatorLeaseResponse(
    string LeaseToken,
    string ClientName,
    DateTimeOffset ExpiresAtUtc);
