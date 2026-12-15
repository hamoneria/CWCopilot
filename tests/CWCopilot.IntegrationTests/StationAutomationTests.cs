using CWCopilot.Agent;
using CWCopilot.Agent.Training;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class StationSessionTests
{
    [Fact]
    public async Task ScheduledWaitingKeepsReceiveAndLeaseButPauseSendsNothingAndPersistsDecision()
    {
        ShiftedClock clock = new(new(2026, 10, 19, 10, 0, 0, TimeSpan.Zero));
        await using Station station = await Station.StartAsync(clock: clock);
        StationAutomationSettings settings = new(14_060_000, InitiateCq: true, ListenBeforeTransmitSeconds: 0,
            Schedule: new("UTC", [new(127, 605, 660)]), Correspondents: new(["XX2TEST"], ["XX3TEST"], RepeatQsoScope.AnyBand));
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot original = await station.Client.GetStationSessionAsync();
        StationSessionSnapshot saved = await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(original.Revision, AgentRunMode.QsoRobot, Automation: settings));
        Assert.Equal(RepeatQsoScope.AnyBand, saved.Automation!.Correspondents!.RepeatScope);
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(saved.Revision, AgentRunMode.QsoRobot, settings, true));
        StationSessionSnapshot waiting = await WaitForAsync(station.Client, static value => value.Stage == "schedule_waiting");
        Assert.Equal(new DateTimeOffset(2026, 10, 19, 10, 5, 0, TimeSpan.Zero), waiting.DeadlineUtc);
        AgentStatusResponse status = await station.Client.GetStatusAsync();
        Assert.True(status.Audio.IsMonitoring);
        Assert.NotNull(status.OperatorLease);
        Assert.False(status.Radio.IsTransmitting);
        await station.Client.PauseStationSessionAsync(new());
        StationSessionSnapshot paused = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.DoesNotContain(paused.History, static item => !item.IsReceived);
        Assert.Contains(paused.Decisions!, static item => item.Code == "schedule_waiting");
        Assert.Null((await station.Client.GetStatusAsync()).OperatorLease);
        using StationSessionStore store = new(new CWCopilotDataPaths(station.Root, station.Root, true).MachineSettingsDirectory);
        StationSessionDocument persisted = (await store.LoadAsync(paused.StationProfileId))!;
        Assert.Equal(paused.Decisions, persisted.Snapshot.Decisions);
        Assert.Equal("XX2TEST", Assert.Single(persisted.Automation!.Correspondents!.PriorityCallsigns));
    }

    [Theory]
    [InlineData(55, "schedule_tx_deferred")]
    [InlineData(60, "schedule_no_window")]
    public async Task FullTransmissionMustFitWindowAndIsNeverStartedAtClosingBoundary(int offset, string expectedDecision)
    {
        DateTimeOffset start = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);
        ShiftedClock clock = new(start.AddSeconds(offset), frozen: true);
        await using Station station = await Station.StartAsync(clock: clock);
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot original = await station.Client.GetStationSessionAsync();
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(original.Revision, AgentRunMode.QsoRobot,
            new(14_060_000, SessionDurationSeconds: 60, InitiateCq: true, ListenBeforeTransmitSeconds: 0,
                Schedule: new("UTC", [new(127, 720, 721)])), true));
        StationSessionSnapshot paused = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.DoesNotContain(paused.History, static item => !item.IsReceived);
        Assert.Contains(paused.Decisions!, item => item.Code == expectedDecision);
        if (offset == 60) Assert.DoesNotContain(paused.Decisions!, static item => item.Code == "schedule_tx_deferred");
        Assert.Equal(0, paused.AutomaticTransmitAttempts);
        Assert.False(station.App.Services.GetRequiredService<TrainingRadio>().IsTransmitting);
        Assert.Null(paused.ErrorCode);
    }

    [Fact]
    public async Task OpeningWindowStartsSameServerSessionAndObserverCanPauseConfirmedVirtualTx()
    {
        ShiftedClock clock = new(new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero));
        await using Station station = await Station.StartAsync(clock: clock);
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot original = await station.Client.GetStationSessionAsync();
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(original.Revision, AgentRunMode.QsoRobot,
            new(14_060_000, WordsPerMinute: 48, SessionDurationSeconds: 120, InitiateCq: true, ListenBeforeTransmitSeconds: 0,
                Schedule: new("UTC", [new(127, 721, 722)])), true));
        await WaitForAsync(station.Client, static value => value.Stage == "schedule_waiting");
        clock.Advance(TimeSpan.FromMinutes(1));
        StationSessionSnapshot transmitting = await WaitForAsync(station.Client, static value => value.TransmitStartedAtUtc is not null);
        Assert.True(transmitting.TransmitStartedAtUtc >= new DateTimeOffset(2026, 10, 19, 12, 1, 0, TimeSpan.Zero));
        await station.Client.PauseStationSessionAsync(new());
        StationSessionSnapshot paused = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Single(paused.History, static item => !item.IsReceived && item.Confirmed);
        Assert.Contains(paused.Decisions!, static item => item.Code == "tx_confirmed");
    }

    [Fact]
    public async Task PrioritySelectionUsesCompleteConfidentTurnsAndExplainsExcludedCandidate()
    {
        await using Station station = await Station.StartAsync();
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot original = await station.Client.GetStationSessionAsync();
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(original.Revision, AgentRunMode.QsoRobot,
            new(14_060_000, WordsPerMinute: 48, Correspondents: new(["XX2TEST"], ["XX3TEST"])), true));
        await WaitForAsync(station.Client, static value => value.Stage == "listening");
        AgentEventHub events = station.App.Services.GetRequiredService<AgentEventHub>();
        void Receive(string text, double confidence = 0.99) => events.Publish(AgentEventType.CwDecoded, "synthetic priority RX", 0,
            new(text, 700, 48, 25, 14_060_000, confidence));
        Receive("CQ DE XX3TEST K");
        await WaitForAsync(station.Client, static value => value.Decisions?.Any(item => item.Code == "correspondent_excluded") == true);
        Receive("CQ DE XX1TEST K");
        Receive("CQ DE XX2TEST K", 0.2);
        Receive("CQ DE");
        Receive("XX2TEST K");
        StationSessionSnapshot transmitting = await WaitForAsync(station.Client, static value => value.TransmitStartedAtUtc is not null);
        Assert.Contains("XX2TEST", transmitting.TransmitText!, StringComparison.Ordinal);
        Assert.DoesNotContain(transmitting.History, static item => !item.IsReceived && item.Text.Contains("XX1TEST", StringComparison.Ordinal));
        Assert.Contains(transmitting.Decisions!, static item => item.Code == "correspondent_selected" && item.Callsign == "XX2TEST");
        await station.Client.PauseStationSessionAsync(new());
        await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
    }

    private sealed class ShiftedClock(DateTimeOffset origin, bool frozen = false) : TimeProvider
    {
        private bool Frozen => frozen;
        private readonly long _started = System.GetTimestamp();
        private long _offsetTicks;
        private readonly object _sync = new();
        private readonly HashSet<ShiftedTimer> _timers = [];
        public override DateTimeOffset GetUtcNow() => origin + (frozen ? TimeSpan.Zero : System.GetElapsedTime(_started)) + TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));
        public void Advance(TimeSpan value)
        {
            Interlocked.Add(ref _offsetTicks, value.Ticks);
            ShiftedTimer[] timers;
            lock (_sync) timers = _timers.ToArray();
            foreach (ShiftedTimer timer in timers) timer.Reschedule();
        }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ShiftedTimer timer = new(this, callback, state);
            lock (_sync) _timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }

        private sealed class ShiftedTimer : ITimer
        {
            private readonly ShiftedClock _owner;
            private readonly ITimer _timer;
            private readonly object _sync = new();
            private DateTimeOffset? _due;
            private TimeSpan _period;
            private bool _disposed;
            public ShiftedTimer(ShiftedClock owner, TimerCallback callback, object? state)
            {
                _owner = owner;
                _timer = System.CreateTimer(_ =>
                {
                    lock (_sync)
                    {
                        if (_disposed) return;
                        _due = _period > TimeSpan.Zero ? owner.GetUtcNow() + _period : null;
                    }
                    callback(state);
                }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (_sync)
                {
                    if (_disposed) return false;
                    _period = period;
                    _due = dueTime == Timeout.InfiniteTimeSpan ? null : _owner.GetUtcNow() + dueTime;
                    return Schedule(dueTime);
                }
            }
            public void Reschedule()
            {
                lock (_sync)
                {
                    if (_disposed) return;
                    TimeSpan delay = _due is { } due ? due - _owner.GetUtcNow() : Timeout.InfiniteTimeSpan;
                    if (_due is not null && delay < TimeSpan.Zero) delay = TimeSpan.Zero;
                    Schedule(delay);
                }
            }
            // Замороженное время движется только через Advance, включая таймер закрытия окна.
            private bool Schedule(TimeSpan delay) => _owner.Frozen
                ? _timer.Change(delay == TimeSpan.Zero ? TimeSpan.Zero : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan)
                : _timer.Change(delay, _period);
            public void Dispose()
            {
                lock (_sync) { _disposed = true; _timer.Dispose(); }
                lock (_owner._sync) _owner._timers.Remove(this);
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
