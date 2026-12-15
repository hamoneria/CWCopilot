using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.UnitTests;

public sealed class WorkedBeforePolicyTests
{
    [Theory]
    [InlineData("xx1test/p", "XX1TEST")]
    [InlineData("XX1TEST/MM", "XX1TEST")]
    [InlineData("XX1TEST/7", "XX1TEST")]
    [InlineData("DL/XX1TEST/P", "DL/XX1TEST")]
    [InlineData("DL/XX1TEST", "DL/XX1TEST")]
    public void NormalizesOnlyOperationalSuffixes(string input, string expected)
    {
        Assert.Equal(expected, CallsignIdentity.NormalizeBase(input));
    }

    [Fact]
    public void PersistedHistoryBlocksOnlyTheSameBandInsideTheWindow()
    {
        DateTimeOffset now = new(2026, 7, 26, 12, 0, 0, TimeSpan.Zero);
        WorkedBeforePolicy policy = new(
            [
                new AgentLogbookEntry(
                    now.AddHours(-2),
                    "XX1TEST/P",
                    14.060m,
                    "CW",
                    "599",
                    "579"),
                new AgentLogbookEntry(
                    now.AddHours(-30),
                    "XX2TEST",
                    14.061m,
                    "CW",
                    "599",
                    "599")
            ],
            new FixedTimeProvider(now),
            TimeSpan.FromHours(24));

        WorkedBeforeMatch sameBand = policy.Evaluate("xx1test", 14_050_000);
        WorkedBeforeMatch otherBand = policy.Evaluate("XX1TEST", 7_030_000);
        WorkedBeforeMatch expired = policy.Evaluate("XX2TEST", 14_050_000);

        Assert.True(sameBand.IsWorkedBefore);
        Assert.False(sameBand.InCurrentSession);
        Assert.Equal(now.AddHours(-2), sameBand.LastWorkedAtUtc);
        Assert.False(otherBand.IsWorkedBefore);
        Assert.False(expired.IsWorkedBefore);
    }

    [Fact]
    public void CurrentSessionProtectionRemainsWhenPersistedWindowIsDisabled()
    {
        DateTimeOffset now = new(2026, 7, 26, 12, 0, 0, TimeSpan.Zero);
        WorkedBeforePolicy policy = new(
            [],
            new FixedTimeProvider(now),
            TimeSpan.Zero);

        policy.MarkWorked("XX1TEST/P", 14_050_000);

        WorkedBeforeMatch sameBand = policy.Evaluate("XX1TEST", 14_060_000);
        WorkedBeforeMatch otherBand = policy.Evaluate("XX1TEST", 7_030_000);
        Assert.True(sameBand.IsWorkedBefore);
        Assert.True(sameBand.InCurrentSession);
        Assert.False(otherBand.IsWorkedBefore);
    }

    [Fact]
    public async Task AgentDecisionUsesPersistedStationLogAndBand()
    {
        string directory = CreateDirectory();
        DateTimeOffset now = new(2026, 7, 26, 12, 0, 0, TimeSpan.Zero);
        try
        {
            using AgentStationProfileStore stations = CreateStationStore(directory);
            AgentStationLogbookStore logbook = new(
                stations,
                directory,
                new FixedTimeProvider(now));
            await logbook.AppendAsync(
                new QsoLogEntry(
                    now.AddHours(-1),
                    "XX1TEST/P",
                    new RadioFrequency(14_060_000),
                    "599",
                    "579"),
                "XX0TEST");
            using AgentWorkedBeforeService service = new(
                stations,
                logbook,
                new FixedTimeProvider(now));

            WorkedBeforeResponse sameBand = await service.CheckAsync(
                new CheckWorkedBeforeRequest("XX1TEST", 14_050_000));
            WorkedBeforeResponse otherBand = await service.CheckAsync(
                new CheckWorkedBeforeRequest("XX1TEST", 7_030_000));

            Assert.Equal(
                WorkedBeforeDecision.WorkedThisBandWithinWindow,
                sameBand.Decision);
            Assert.False(sameBand.AutomaticReplyAllowed);
            Assert.Equal(now.AddHours(-1), sameBand.LastWorkedAtUtc);
            Assert.Equal(
                WorkedBeforeDecision.WorkedOtherBandWithinWindow,
                otherBand.Decision);
            Assert.True(otherBand.AutomaticReplyAllowed);
            Assert.Equal("20 m", otherBand.OtherBandName);
            WorkedBeforeResponse anyBand = await service.CheckAsync(new("XX1TEST", 7_030_000, Scope: RepeatQsoScope.AnyBand));
            Assert.False(anyBand.AutomaticReplyAllowed);
            Assert.Equal(WorkedBeforeDecision.WorkedOtherBandWithinWindow, anyBand.Decision);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AgentReservationIsAtomicAcrossConcurrentSessions()
    {
        string directory = CreateDirectory();
        DateTimeOffset now = new(2026, 7, 26, 12, 0, 0, TimeSpan.Zero);
        try
        {
            using AgentStationProfileStore stations = CreateStationStore(directory);
            AgentStationLogbookStore logbook = new(
                stations,
                directory,
                new FixedTimeProvider(now));
            using AgentWorkedBeforeService service = new(
                stations,
                logbook,
                new FixedTimeProvider(now));

            WorkedBeforeResponse[] responses = await Task.WhenAll(
                service.CheckAsync(new CheckWorkedBeforeRequest(
                    "XX1TEST",
                    14_050_000,
                    SessionId: "session-a",
                    Reserve: true,
                    ReservationSeconds: 120)),
                service.CheckAsync(new CheckWorkedBeforeRequest(
                    "XX1TEST/P",
                    14_060_000,
                    SessionId: "session-b",
                    Reserve: true,
                    ReservationSeconds: 120)));

            Assert.Single(responses, static response => response.Reserved);
            Assert.Single(
                responses,
                static response =>
                    response.Decision == WorkedBeforeDecision.ReservedByAnotherSession);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AgentReservationCanRenewReleaseAndExpireSafely()
    {
        string directory = CreateDirectory();
        MutableTimeProvider clock = new(
            new DateTimeOffset(2026, 7, 26, 12, 0, 0, TimeSpan.Zero));
        try
        {
            using AgentStationProfileStore stations = CreateStationStore(directory);
            AgentStationLogbookStore logbook = new(stations, directory, clock);
            using AgentWorkedBeforeService service = new(stations, logbook, clock);
            CheckWorkedBeforeRequest request = new(
                "XX1TEST",
                14_050_000,
                SessionId: "session-a",
                ReservationSeconds: 30,
                ReservationAction: WorkedReservationAction.Acquire);

            WorkedBeforeResponse acquired = await service.CheckAsync(request);
            clock.Advance(TimeSpan.FromSeconds(20));
            WorkedBeforeResponse renewed = await service.CheckAsync(
                request with { ReservationAction = WorkedReservationAction.Renew });
            DateTimeOffset? renewedUntil = renewed.ReservationExpiresAtUtc;
            clock.Advance(TimeSpan.FromSeconds(20));
            WorkedBeforeResponse blocked = await service.CheckAsync(
                request with
                {
                    SessionId = "session-b",
                    ReservationAction = WorkedReservationAction.Acquire
                });
            await service.CheckAsync(
                request with { ReservationAction = WorkedReservationAction.Release });
            WorkedBeforeResponse reacquired = await service.CheckAsync(
                request with
                {
                    SessionId = "session-b",
                    ReservationAction = WorkedReservationAction.Acquire
                });
            clock.Advance(TimeSpan.FromSeconds(31));
            WorkedBeforeResponse renewAfterExpiry = await service.CheckAsync(
                request with
                {
                    SessionId = "session-b",
                    ReservationAction = WorkedReservationAction.Renew
                });
            WorkedBeforeResponse afterExpiry = await service.CheckAsync(
                request with
                {
                    SessionId = "session-c",
                    ReservationAction = WorkedReservationAction.Acquire
                });

            Assert.True(acquired.Reserved);
            Assert.Equal(
                new DateTimeOffset(2026, 7, 26, 12, 0, 50, TimeSpan.Zero),
                renewedUntil);
            Assert.Equal(
                WorkedBeforeDecision.ReservedByAnotherSession,
                blocked.Decision);
            Assert.True(reacquired.Reserved);
            Assert.Equal(
                WorkedBeforeDecision.ReservationNotOwned,
                renewAfterExpiry.Decision);
            Assert.False(renewAfterExpiry.AutomaticReplyAllowed);
            Assert.False(renewAfterExpiry.Reserved);
            Assert.True(afterExpiry.Reserved);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AgentCommitReleasesReservationAfterAdifAppend()
    {
        string directory = CreateDirectory();
        DateTimeOffset now = new(2026, 7, 26, 12, 0, 0, TimeSpan.Zero);
        try
        {
            using AgentStationProfileStore stations = CreateStationStore(directory);
            FixedTimeProvider clock = new(now);
            AgentStationLogbookStore logbook = new(stations, directory, clock);
            using AgentWorkedBeforeService service = new(stations, logbook, clock);
            CheckWorkedBeforeRequest request = new(
                "XX1TEST",
                14_050_000,
                SessionId: "session-a",
                ReservationAction: WorkedReservationAction.Acquire);
            Assert.True((await service.CheckAsync(request)).Reserved);
            await logbook.AppendAsync(
                new QsoLogEntry(
                    now,
                    "XX1TEST",
                    new RadioFrequency(14_050_000),
                    "599",
                    "579"),
                "XX0TEST");

            WorkedBeforeResponse committed = await service.CheckAsync(
                request with { ReservationAction = WorkedReservationAction.Commit });
            WorkedBeforeResponse inspected = await service.CheckAsync(
                new CheckWorkedBeforeRequest("XX1TEST", 14_050_000));

            Assert.False(committed.Reserved);
            Assert.Equal(
                WorkedBeforeDecision.WorkedThisBandWithinWindow,
                inspected.Decision);
            Assert.False(inspected.AutomaticReplyAllowed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task WorkedHistoryPersistsAcrossRestartAndIsIsolatedByStationAndBand()
    {
        string directory = CreateDirectory();
        DateTimeOffset now = new(2026, 7, 27, 12, 0, 0, TimeSpan.Zero);
        FixedTimeProvider clock = new(now);
        try
        {
            using (AgentStationProfileStore firstStore = CreateStationStore(directory))
            {
                AgentStationLogbookStore firstLogbook = new(
                    firstStore,
                    directory,
                    clock);
                await firstLogbook.AppendAsync(
                    new QsoLogEntry(
                        now,
                        "XX1TEST/P",
                        new RadioFrequency(14_060_000),
                        "599",
                        "579"),
                    "XX0TEST");
            }

            using AgentStationProfileStore restartedStore =
                CreateStationStore(directory);
            AgentStationLogbookStore restartedLogbook = new(
                restartedStore,
                directory,
                clock);
            using AgentWorkedBeforeService restartedService = new(
                restartedStore,
                restartedLogbook,
                clock);

            WorkedBeforeResponse sameBand = await restartedService.CheckAsync(
                new CheckWorkedBeforeRequest("XX1TEST", 14_050_000));
            WorkedBeforeResponse otherBand = await restartedService.CheckAsync(
                new CheckWorkedBeforeRequest("XX1TEST", 7_030_000));
            AgentStationProfilesResponse created = await restartedStore.CreateAsync(
                "Synthetic secondary",
                AgentStationProfileStore.Icom7100ModelId);
            string secondaryId = Assert.Single(
                created.Profiles,
                profile => profile.Name == "Synthetic secondary").Id;
            await restartedStore.ActivateAsync(secondaryId);
            WorkedBeforeResponse otherStation = await restartedService.CheckAsync(
                new CheckWorkedBeforeRequest("XX1TEST", 14_050_000));

            Assert.Equal(
                WorkedBeforeDecision.WorkedThisBandWithinWindow,
                sameBand.Decision);
            Assert.False(sameBand.AutomaticReplyAllowed);
            Assert.Equal(
                WorkedBeforeDecision.WorkedOtherBandWithinWindow,
                otherBand.Decision);
            Assert.True(otherBand.AutomaticReplyAllowed);
            Assert.Equal(WorkedBeforeDecision.NeverWorked, otherStation.Decision);
            Assert.True(otherStation.AutomaticReplyAllowed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static AgentStationProfileStore CreateStationStore(string directory) => new(
        Path.Combine(directory, "station-profiles.json"),
        Path.Combine(directory, "radio.json"),
        Path.Combine(directory, "operator.json"));

    private static string CreateDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-worked-before-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan value) => _now += value;
    }
}
