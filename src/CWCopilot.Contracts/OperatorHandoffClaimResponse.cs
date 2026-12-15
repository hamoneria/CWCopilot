namespace CWCopilot.Contracts;

public sealed record OperatorHandoffClaimResponse(
    OperatorHandoffState State,
    OperatorLeaseResponse? Lease);
