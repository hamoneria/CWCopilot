using CWCopilot.Agent;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class QsoRobotArmManagerTests
{
    private static readonly Uri Loopback = new("http://127.0.0.1:7310");

    [Fact]
    public void CapabilityIsDisabledByDefault()
    {
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        QsoRobotArmManager manager = new(new AgentOptions(Loopback), time);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => manager.Arm(
                CreateArmRequest(),
                "synthetic-lease",
                CreateLease(time),
                ["20 m"]));

        Assert.Contains(
            "capability is disabled",
            exception.Message,
            StringComparison.Ordinal);
        Assert.False(manager.GetStatus().CapabilityEnabled);
        Assert.False(manager.GetStatus().IsArmed);
    }

    [Fact]
    public void ExplicitArmIsBoundedByLeaseAndConsumesMessageBudget()
    {
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        QsoRobotArmManager manager = new(CreateEnabledOptions(), time);

        QsoRobotArmStatus armed = manager.Arm(
            CreateArmRequest() with { MaximumMessages = 2 },
            "synthetic-lease",
            CreateLease(time),
            ["20 m"]);
        QsoRobotArmStatus afterFirst = manager.AuthorizeAndConsume(
            "synthetic-lease",
            CreateSendRequest());
        QsoRobotArmStatus afterSecond = manager.AuthorizeAndConsume(
            "synthetic-lease",
            CreateSendRequest());

        Assert.True(armed.IsArmed);
        Assert.Equal(2, armed.RemainingMessages);
        Assert.Equal(1, afterFirst.RemainingMessages);
        Assert.Equal(0, afterSecond.RemainingMessages);
        Assert.False(afterSecond.IsArmed);
        Assert.False(manager.GetStatus().IsArmed);
    }

    [Fact]
    public void RejectsDifferentLeaseAndParametersOutsideArm()
    {
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        QsoRobotArmManager manager = new(CreateEnabledOptions(), time);
        manager.Arm(CreateArmRequest(), "synthetic-lease", CreateLease(time), ["20 m"]);

        Assert.Throws<UnauthorizedAccessException>(
            () => manager.AuthorizeAndConsume("other-lease", CreateSendRequest()));
        Assert.Throws<InvalidOperationException>(
            () => manager.AuthorizeAndConsume(
                "synthetic-lease",
                CreateSendRequest() with { RfPowerLevel = 14 }));
        Assert.Equal(3, manager.GetStatus().RemainingMessages);
    }

    [Fact]
    public void ExpiresWithoutPersistentOrHardwareState()
    {
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        QsoRobotArmManager manager = new(CreateEnabledOptions(), time);
        manager.Arm(
            CreateArmRequest() with { DurationSeconds = 10 },
            "synthetic-lease",
            CreateLease(time),
            ["20 m"]);

        time.Advance(TimeSpan.FromSeconds(11));

        Assert.False(manager.GetStatus().IsArmed);
        Assert.Throws<UnauthorizedAccessException>(
            () => manager.AuthorizeAndConsume("synthetic-lease", CreateSendRequest()));
    }

    [Fact]
    public void StopStyleDisarmDoesNotRequireLease()
    {
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        QsoRobotArmManager manager = new(CreateEnabledOptions(), time);
        manager.Arm(CreateArmRequest(), "synthetic-lease", CreateLease(time), ["20 m"]);

        bool changed = manager.Disarm();

        Assert.True(changed);
        Assert.False(manager.GetStatus().IsArmed);
    }

    [Fact]
    public void RejectsArmOutsidePrivateAntennaProfile()
    {
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        QsoRobotArmManager manager = new(CreateEnabledOptions(), time);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => manager.Arm(
                CreateArmRequest(),
                "synthetic-lease",
                CreateLease(time),
                ["2 m"]));

        Assert.Contains(
            "antenna profile",
            exception.Message,
            StringComparison.Ordinal);
        Assert.False(manager.GetStatus().IsArmed);
    }

    [Fact]
    public void RejectsArmAboveStationBandPowerLimit()
    {
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        QsoRobotArmManager manager = new(CreateEnabledOptions(), time);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => manager.Arm(
                CreateArmRequest(),
                "synthetic-lease",
                CreateLease(time),
                ["20 m"],
                new Dictionary<string, int> { ["20 m"] = 7 }));

        Assert.Contains("7/255", exception.Message, StringComparison.Ordinal);
        Assert.False(manager.GetStatus().IsArmed);
    }

    [Fact]
    public void AcceptsFullCwSpeedAndPowerAboveFormerRobotCapWithinStationProfile()
    {
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        QsoRobotArmManager manager = new(CreateEnabledOptions(), time);

        QsoRobotArmStatus armed = manager.Arm(
            CreateArmRequest() with
            {
                RfPowerLevel = 200,
                WordsPerMinute = 48
            },
            "synthetic-lease",
            CreateLease(time),
            ["20 m"],
            new Dictionary<string, int> { ["20 m"] = 200 });

        Assert.True(armed.IsArmed);
        Assert.Equal(200, armed.RfPowerLevel);
        Assert.Equal(48, armed.WordsPerMinute);
    }

    private static AgentOptions CreateEnabledOptions() => new(Loopback)
    {
        AutomaticTxCapabilityEnabled = true
    };

    private static QsoRobotArmRequest CreateArmRequest() => new(
        AgentProtocol.QsoRobotArmConfirmation,
        FrequencyHz: 14_060_000,
        RfPowerLevel: 13,
        WordsPerMinute: 20,
        DurationSeconds: 60,
        MaximumMessages: 3);

    private static SendCwRequest CreateSendRequest() => new(
        "CQ DE XX0TEST",
        WordsPerMinute: 20,
        FrequencyHz: 14_060_000,
        RfPowerLevel: 13,
        AgentProtocol.QsoRobotCwConfirmation);

    private static OperatorLeaseSummary CreateLease(ManualTimeProvider time) =>
        new("Synthetic Robot", time.GetUtcNow().AddMinutes(5));

    private sealed class ManualTimeProvider(DateTimeOffset current) : TimeProvider
    {
        private DateTimeOffset _current = current;

        public override DateTimeOffset GetUtcNow() => _current;

        public void Advance(TimeSpan duration) => _current += duration;
    }
}
