using CWCopilot.Contracts;

namespace CWCopilot.Agent;

public sealed class OperatorLeaseUnavailableException(OperatorLeaseSummary currentLease)
    : InvalidOperationException("Another operator already owns the control lease.")
{
    public OperatorLeaseSummary CurrentLease { get; } = currentLease;
}
