using CWCopilot.Domain.Radio;

namespace CWCopilot.UnitTests;

public sealed class TransmitBandPolicyTests
{
    [Fact]
    public void EmptyProfileDeniesTransmitByDefault()
    {
        Assert.False(TransmitBandPolicy.IsAllowed([], new RadioFrequency(14_060_000)));
        Assert.Throws<InvalidOperationException>(
            () => TransmitBandPolicy.EnsureAllowed(null, new RadioFrequency(14_060_000)));
    }

    [Fact]
    public void AllowsOnlyBandsSelectedInPrivateProfile()
    {
        string[] selected = TransmitBandPolicy.Normalize(["2 M", "12 m", "2 m"]);

        Assert.Equal(["12 m", "2 m"], selected);
        Assert.True(TransmitBandPolicy.IsAllowed(selected, new RadioFrequency(24_900_000)));
        Assert.True(TransmitBandPolicy.IsAllowed(selected, new RadioFrequency(144_050_000)));
        Assert.False(TransmitBandPolicy.IsAllowed(selected, new RadioFrequency(14_060_000)));
    }

    [Fact]
    public void RejectsUnknownBandName()
    {
        Assert.Throws<ArgumentException>(() => TransmitBandPolicy.Normalize(["synthetic band"]));
    }
}
