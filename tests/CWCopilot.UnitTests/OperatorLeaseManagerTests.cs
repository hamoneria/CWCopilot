using CWCopilot.Agent;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class OperatorLeaseManagerTests
{
    [Fact]
    public void AllowsOnlyOneOperatorUntilLeaseExpires()
    {
        ManualTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OperatorLeaseManager manager = new(time);

        OperatorLeaseResponse first = manager.Acquire("Synthetic GUI", 30);
        OperatorLeaseUnavailableException conflict = Assert.Throws<OperatorLeaseUnavailableException>(
            () => manager.Acquire("Synthetic CLI", 30));
        time.Advance(TimeSpan.FromSeconds(31));
        OperatorLeaseResponse second = manager.Acquire("Synthetic CLI", 30);

        Assert.NotEmpty(first.LeaseToken);
        Assert.NotEqual(first.LeaseToken, second.LeaseToken);
        Assert.Equal("Synthetic GUI", conflict.CurrentLease.ClientName);
        Assert.DoesNotContain(first.LeaseToken, conflict.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RenewsAndReleasesOnlyWithMatchingSecretToken()
    {
        ManualTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OperatorLeaseManager manager = new(time);
        OperatorLeaseResponse lease = manager.Acquire("Synthetic GUI", 30);

        time.Advance(TimeSpan.FromSeconds(5));
        OperatorLeaseResponse renewed = manager.Renew(lease.LeaseToken, 60);

        Assert.True(manager.IsOwner(lease.LeaseToken));
        Assert.False(manager.Release("synthetic-invalid-token"));
        Assert.True(manager.Release(lease.LeaseToken));
        Assert.Null(manager.GetSummary());
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(60), renewed.ExpiresAtUtc);
    }

    [Fact]
    public void ApprovedHandoffAtomicallyReservesLeaseForRequester()
    {
        ManualTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OperatorLeaseManager manager = new(time);
        OperatorLeaseResponse owner = manager.Acquire("Synthetic Owner", 120);
        OperatorHandoffTicket ticket = manager.RequestHandoff("Synthetic Requester", 120);

        Assert.True(manager.CanResolveHandoff(owner.LeaseToken, ticket.Handoff.RequestId));
        OperatorHandoffSummary approved = manager.ApproveHandoff(
            owner.LeaseToken,
            ticket.Handoff.RequestId);
        OperatorHandoffClaimResponse claim = manager.ClaimHandoff(ticket.ClaimToken);

        Assert.Equal(OperatorHandoffState.Approved, approved.State);
        Assert.Equal(OperatorHandoffState.Approved, claim.State);
        Assert.NotNull(claim.Lease);
        Assert.Equal("Synthetic Requester", claim.Lease.ClientName);
        Assert.True(manager.IsOwner(claim.Lease.LeaseToken));
        Assert.False(manager.IsOwner(owner.LeaseToken));
        Assert.Throws<OperatorLeaseUnavailableException>(
            () => manager.Acquire("Synthetic Third Client", 30));
        Assert.Throws<InvalidOperationException>(
            () => manager.RequestHandoff("Synthetic Third Client", 30));
    }

    [Fact]
    public void OnlyOwnerCanApproveAndOnlyRequesterCanClaim()
    {
        ManualTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OperatorLeaseManager manager = new(time);
        OperatorLeaseResponse owner = manager.Acquire("Synthetic Owner", 120);
        OperatorHandoffTicket ticket = manager.RequestHandoff("Synthetic Requester", 120);

        Assert.False(manager.CanResolveHandoff("invalid-owner-token", ticket.Handoff.RequestId));
        Assert.Throws<UnauthorizedAccessException>(
            () => manager.ApproveHandoff("invalid-owner-token", ticket.Handoff.RequestId));
        Assert.Throws<UnauthorizedAccessException>(
            () => manager.ClaimHandoff("invalid-claim-token"));
        Assert.True(manager.IsOwner(owner.LeaseToken));
    }

    [Fact]
    public void DeniedAndExpiredHandoffsNeverProvideLease()
    {
        ManualTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OperatorLeaseManager manager = new(time);
        OperatorLeaseResponse owner = manager.Acquire("Synthetic Owner", 120);
        OperatorHandoffTicket deniedTicket = manager.RequestHandoff("Synthetic Requester", 120);

        manager.DenyHandoff(owner.LeaseToken, deniedTicket.Handoff.RequestId);
        OperatorHandoffClaimResponse denied = manager.ClaimHandoff(deniedTicket.ClaimToken);

        Assert.Equal(OperatorHandoffState.Denied, denied.State);
        Assert.Null(denied.Lease);

        time.Advance(TimeSpan.FromSeconds(31));
        OperatorHandoffTicket expiredTicket = manager.RequestHandoff("Synthetic Requester", 120);
        time.Advance(TimeSpan.FromSeconds(61));
        OperatorHandoffClaimResponse expired = manager.ClaimHandoff(expiredTicket.ClaimToken);

        Assert.Equal(OperatorHandoffState.Expired, expired.State);
        Assert.Null(expired.Lease);
    }

    private sealed class ManualTimeProvider(DateTimeOffset current) : TimeProvider
    {
        private DateTimeOffset _current = current;

        public override DateTimeOffset GetUtcNow() => _current;

        public void Advance(TimeSpan duration) => _current += duration;
    }
}
