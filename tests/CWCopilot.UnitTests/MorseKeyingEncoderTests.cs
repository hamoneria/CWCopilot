using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.UnitTests;

public sealed class MorseKeyingEncoderTests
{
    [Fact]
    public void EncodesStandardSymbolAndGapDurations()
    {
        MorseKeyingPlan plan = MorseKeyingEncoder.Encode("ET E", 20);

        Assert.Equal("ET E", plan.Text);
        Assert.Equal(TimeSpan.FromMilliseconds(60), plan.UnitDuration);
        Assert.Equal(
            [
                new MorseKeyingEvent(true, TimeSpan.FromMilliseconds(60)),
                new MorseKeyingEvent(false, TimeSpan.FromMilliseconds(180)),
                new MorseKeyingEvent(true, TimeSpan.FromMilliseconds(180)),
                new MorseKeyingEvent(false, TimeSpan.FromMilliseconds(420)),
                new MorseKeyingEvent(true, TimeSpan.FromMilliseconds(60))
            ],
            plan.Events);
        Assert.Equal(TimeSpan.FromMilliseconds(900), plan.TotalDuration);
    }

    [Fact]
    public void EncoderOutputCanBeDecodedBack()
    {
        MorseKeyingPlan plan = MorseKeyingEncoder.Encode("CQ XX0TEST", 24);

        string decoded = MorseTimingDecoder.Decode(plan.Events, plan.UnitDuration);

        Assert.Equal(plan.Text, decoded);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(61)]
    public void RejectsUnsafeOrImplausibleSpeed(int wordsPerMinute)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MorseKeyingEncoder.Encode("TEST", wordsPerMinute));
    }
}
