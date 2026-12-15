using CWCopilot.Contracts;

namespace CWCopilot.Agent;

public sealed class OperatorActivityStore(OperatorLeaseManager leases, TimeProvider clock)
{
    private readonly object _sync = new();
    private string? _lease;
    private OperatorActivity? _activity;
    public OperatorActivity? Read()
    {
        lock (_sync) return _lease is not null && leases.IsOwner(_lease) && _activity is not null &&
            clock.GetUtcNow() - _activity.UpdatedAtUtc < TimeSpan.FromSeconds(5) ? _activity : null;
    }
    public void Write(string lease, OperatorActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (!leases.IsOwner(lease)) throw new UnauthorizedAccessException();
        if (activity.DraftText is null || activity.DraftText.Length > 1024 ||
            activity.QsoPhase is null || activity.QsoPhase.Length > 512 ||
            activity.Explanation is null || activity.Explanation.Length > 4096 ||
            activity.NextAction is null || activity.NextAction.Length > 1024 ||
            activity.Correspondent is null || activity.Correspondent.Length > 128 ||
            activity.WordsPerMinute is < 5 or > 60)
            throw new ArgumentException("Invalid operator activity.", nameof(activity));
        lock (_sync)
        {
            _lease = lease;
            _activity = activity with { UpdatedAtUtc = clock.GetUtcNow() };
        }
    }
}
