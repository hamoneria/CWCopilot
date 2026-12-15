namespace CWCopilot.Contracts;

public sealed record RequestOperatorHandoffRequest(
    string ClientName,
    int RequestedDurationSeconds = 120);
