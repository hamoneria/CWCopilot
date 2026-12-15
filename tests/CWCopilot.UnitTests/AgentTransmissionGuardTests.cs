using CWCopilot.Agent;

namespace CWCopilot.UnitTests;

public sealed class AgentTransmissionGuardTests
{
    [Fact]
    public void ShutdownWaitsForAcceptedCommandAndStopThenPermanentlyBlocksRobotAndManualCommands()
    {
        OperatorLeaseManager leases = new(TimeProvider.System);
        string token = leases.Acquire("synthetic operator", 120).LeaseToken;
        using AgentTransmissionGuard guard = new(leases, TimeProvider.System);
        int reservations = 0;
        bool Reserve() { reservations++; return true; }
        using (AgentTransmissionGuard.Transmission active = guard.Begin(token, CancellationToken.None))
            Assert.False(guard.TryBeginShutdown(Reserve));
        using (guard.BeginStop()) Assert.False(guard.TryBeginShutdown(Reserve));
        Assert.Equal(0, reservations);
        Assert.False(guard.TryBeginShutdown(() => false));
        using (guard.Begin(token, CancellationToken.None)) { }
        Assert.True(guard.TryBeginShutdown(Reserve));
        Assert.Equal(1, reservations);
        Assert.Throws<InvalidOperationException>(() => guard.Begin(token, CancellationToken.None));
        Assert.Throws<InvalidOperationException>(() => guard.TransferToAutomation(token));
        Assert.False(guard.TryBeginShutdown(Reserve));
        Assert.Equal(1, reservations);
    }

    [Fact]
    public void DeadlineUsesElapsedTimeAndCancelsWithoutAnyClientActivity()
    {
        ManualTime time = new();
        OperatorLeaseManager leases = new(time);
        string token = leases.Acquire("synthetic operator", 300).LeaseToken;
        AgentTransmissionGuard guard = new(leases, time);
        using AgentTransmissionGuard.Transmission active = guard.Begin(token, CancellationToken.None);

        time.Elapsed = AgentTransmissionGuard.MaximumOperationDuration - TimeSpan.FromMilliseconds(1);
        Assert.Null(guard.TakeStopReason());
        time.Elapsed += TimeSpan.FromMilliseconds(1);
        Assert.Contains("deadline", guard.TakeStopReason(), StringComparison.Ordinal);
        Assert.True(active.Cancellation.IsCancellationRequested);
        Assert.Null(guard.TakeStopReason());
    }

    [Fact]
    public void LosingControlStopsTransmissionEvenWhenItsDeadlineHasNotExpired()
    {
        ManualTime time = new();
        OperatorLeaseManager leases = new(time);
        string token = leases.Acquire("synthetic operator", 10).LeaseToken;
        AgentTransmissionGuard guard = new(leases, time);
        using AgentTransmissionGuard.Transmission active = guard.Begin(token, CancellationToken.None);

        time.UtcNow += TimeSpan.FromSeconds(11);
        Assert.Contains("control expired", guard.TakeStopReason(), StringComparison.Ordinal);
        Assert.True(active.Cancellation.IsCancellationRequested);
    }

    [Fact]
    public void StopCancelsActiveCommandAndRejectsNewCommandsUntilFinished()
    {
        ManualTime time = new();
        OperatorLeaseManager leases = new(time);
        string token = leases.Acquire("synthetic operator", 120).LeaseToken;
        AgentTransmissionGuard guard = new(leases, time);
        AgentTransmissionGuard.Transmission active = guard.Begin(token, CancellationToken.None);
        Assert.Throws<InvalidOperationException>(() => guard.Begin(token, CancellationToken.None));
        using (guard.BeginStop())
        {
            Assert.True(active.Cancellation.IsCancellationRequested);
            active.Dispose();
            Assert.Throws<InvalidOperationException>(() => guard.Begin(token, CancellationToken.None));
        }
        using AgentTransmissionGuard.Transmission next = guard.Begin(token, CancellationToken.None);
        Assert.False(next.Cancellation.IsCancellationRequested);
    }

    [Fact]
    public void DroppedRequestTriggersServerStopAndNoRequestIsSilentlyQueued()
    {
        ManualTime time = new();
        OperatorLeaseManager leases = new(time);
        string token = leases.Acquire("synthetic operator", 120).LeaseToken;
        AgentTransmissionGuard guard = new(leases, time);
        using CancellationTokenSource client = new();
        using AgentTransmissionGuard.Transmission active = guard.Begin(token, client.Token);
        client.Cancel();
        Assert.Equal("transmission request cancelled", guard.TakeStopReason());
        Assert.Throws<InvalidOperationException>(() => guard.Begin(token, CancellationToken.None));
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public TimeSpan Elapsed { get; set; }
        public override DateTimeOffset GetUtcNow() => UtcNow;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
    }
}
