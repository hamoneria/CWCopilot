using CWCopilot.Contracts;

namespace CWCopilot.Agent;

internal sealed record OperatorHandoff(
    string RequestId,
    string ClaimToken,
    string RequesterClientName,
    int RequestedDurationSeconds,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    OperatorHandoffState State,
    OperatorLease? ApprovedLease = null,
    DateTimeOffset? RetainUntilUtc = null);
