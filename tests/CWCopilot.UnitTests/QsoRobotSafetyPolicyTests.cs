using CWCopilot.Application.Qso;

namespace CWCopilot.UnitTests;

public sealed class QsoRobotSafetyPolicyTests
{
    [Fact]
    public void DefaultPolicyKeepsAutomaticTransmitLocked()
    {
        QsoRobotSafetyPolicy policy = new();

        QsoRobotPolicyDecision decision = policy.Evaluate(CreateSafeContext());

        Assert.False(decision.Allowed);
        Assert.Equal("operator_lock", decision.Code);
    }

    [Fact]
    public void ExplicitDryRunAllowsOnlyFullySafeContext()
    {
        QsoRobotSafetyPolicy policy = new(CreateEnabledOptions());

        QsoRobotPolicyDecision decision = policy.Evaluate(CreateSafeContext());

        Assert.True(decision.Allowed);
        Assert.Equal("allowed", decision.Code);
        Assert.Contains(
            "does not command hardware",
            decision.Reason,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(144_550_000, "frequency_outside_cw_segment")]
    [InlineData(14_060_000, "rf_power_limit")]
    public void RejectsUnsafeFrequencyOrPower(long frequencyHz, string expectedCode)
    {
        QsoRobotSafetyPolicy policy = new(CreateEnabledOptions());
        QsoRobotTransmitContext context = CreateSafeContext() with
        {
            FrequencyHz = frequencyHz,
            RfPowerLevel = expectedCode == "rf_power_limit" ? 14 : 13
        };

        QsoRobotPolicyDecision decision = policy.Evaluate(context);

        Assert.False(decision.Allowed);
        Assert.Equal(expectedCode, decision.Code);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10_000_000_001)]
    public void ImpossibleFrequencyIsDeniedWithoutThrowing(long frequencyHz)
    {
        QsoRobotSafetyPolicy policy = new(CreateEnabledOptions());

        QsoRobotPolicyDecision decision = policy.Evaluate(
            CreateSafeContext() with { FrequencyHz = frequencyHz });

        Assert.False(decision.Allowed);
        Assert.Equal("frequency_outside_cw_segment", decision.Code);
    }

    [Fact]
    public void StopAlwaysWinsEvenWhenBothEnableGatesAreOpen()
    {
        QsoRobotSafetyPolicy policy = new(CreateEnabledOptions());

        QsoRobotPolicyDecision decision = policy.Evaluate(
            CreateSafeContext() with { StopRequested = true });

        Assert.False(decision.Allowed);
        Assert.Equal("stop_requested", decision.Code);
    }

    [Fact]
    public void EnforcesCrossMidnightUtcWindow()
    {
        QsoRobotSafetyPolicy policy = new(
            CreateEnabledOptions() with
            {
                AllowedFromUtc = new TimeOnly(22, 0),
                AllowedUntilUtc = new TimeOnly(2, 0)
            });

        QsoRobotPolicyDecision inside = policy.Evaluate(
            CreateSafeContext() with
            {
                EvaluatedAtUtc = new DateTimeOffset(2030, 1, 1, 23, 0, 0, TimeSpan.Zero)
            });
        QsoRobotPolicyDecision outside = policy.Evaluate(
            CreateSafeContext() with
            {
                EvaluatedAtUtc = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero)
            });

        Assert.True(inside.Allowed);
        Assert.Equal("outside_time_window", outside.Code);
    }

    private static QsoRobotSafetyOptions CreateEnabledOptions() => new()
    {
        OperatorEnabled = true,
        AgentAutomaticTransmitCapabilityEnabled = true
    };

    private static QsoRobotTransmitContext CreateSafeContext() => new(
        new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero),
        FrequencyHz: 14_060_000,
        RfPowerLevel: 13,
        MessageCharacters: 40,
        EstimatedDuration: TimeSpan.FromSeconds(20),
        AttemptsAlreadyMade: 0,
        SessionElapsed: TimeSpan.FromMinutes(1),
        OperatorProfileConfigured: true,
        RadioReady: true,
        ReceivePipelineHealthy: true,
        StopRequested: false);
}
