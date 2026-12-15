using CWCopilot.Domain.Radio;

namespace CWCopilot.UnitTests;

public sealed class RadioFrequencyTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10_000_000_001)]
    public void ConstructorRejectsOutOfRangeValue(long hertz)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RadioFrequency(hertz));
    }

    [Fact]
    public void FromMegahertzConvertsToHertz()
    {
        RadioFrequency frequency = RadioFrequency.FromMegahertz(14.060m);

        Assert.Equal(14_060_000, frequency.Hertz);
        Assert.Equal("14.060000 MHz", frequency.ToString());
    }
}
