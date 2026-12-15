using CWCopilot.Domain.Radio;

namespace CWCopilot.UnitTests;

public sealed class TransmitPowerLimitPolicyTests
{
    [Fact]
    public void MigratesAllowedBandToConservativeDefaultWithoutRaisingPower()
    {
        IReadOnlyDictionary<string, int> limits = TransmitPowerLimitPolicy.Normalize(
            ["20 m"],
            configuredLimits: null);

        Assert.Equal(TransmitPowerLimitPolicy.DefaultMaximumRfPowerLevel, limits["20 m"]);
    }

    [Fact]
    public void EnforcesIndependentLimitForActualFrequencyBand()
    {
        Dictionary<string, int> limits = new(StringComparer.OrdinalIgnoreCase)
        {
            ["20 m"] = 128,
            ["2 m"] = 13
        };

        TransmitPowerLimitPolicy.EnsureWithinLimit(
            ["20 m", "2 m"],
            limits,
            new RadioFrequency(14_060_000),
            requestedRfPowerLevel: 128);
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            TransmitPowerLimitPolicy.EnsureWithinLimit(
                ["20 m", "2 m"],
                limits,
                new RadioFrequency(144_050_000),
                requestedRfPowerLevel: 14));

        Assert.Contains("13/255", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsInvalidConfiguredLimit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TransmitPowerLimitPolicy.Normalize(
                ["20 m"],
                new Dictionary<string, int> { ["20 m"] = 256 }));
    }
}
