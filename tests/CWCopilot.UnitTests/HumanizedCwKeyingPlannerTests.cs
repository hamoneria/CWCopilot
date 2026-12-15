using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.UnitTests;

public sealed class HumanizedCwKeyingPlannerTests
{
    [Fact]
    public void PreciseModeKeepsTheOriginalPlanExactly()
    {
        MorseKeyingPlan expected = MorseKeyingEncoder.Encode("CQ DE XX0TEST K", 20);

        MorseKeyingPlan actual = HumanizedCwKeyingPlanner.Create(
            expected.Text,
            expected.WordsPerMinute,
            humanizedTiming: false,
            timingSeed: 1234);

        Assert.Equal(expected.Text, actual.Text);
        Assert.Equal(expected.WordsPerMinute, actual.WordsPerMinute);
        Assert.Equal(expected.UnitDuration, actual.UnitDuration);
        Assert.Equal(expected.Events, actual.Events);
        Assert.Null(actual.Segments);
    }

    [Fact]
    public void HumanizedModeIsDeterministicAndNeverChangesText()
    {
        const string text = "CQ CQ DE XX0TEST XX0TEST K";

        MorseKeyingPlan first = HumanizedCwKeyingPlanner.Create(text, 10, true, 1234);
        MorseKeyingPlan second = HumanizedCwKeyingPlanner.Create(text, 10, true, 1234);

        Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", first.Text);
        Assert.Equal(first.Events, second.Events);
        Assert.Equal(first.EffectiveSegments, second.EffectiveSegments);
        Assert.True(first.EffectiveSegments.Count > 1);
        Assert.Contains(first.EffectiveSegments, static segment => segment.PauseAfter > TimeSpan.Zero);
        Assert.All(first.EffectiveSegments, static segment =>
            Assert.InRange(segment.WordsPerMinute, 8, 12));
        Assert.Equal(
            first.Text,
            string.Join(' ', first.EffectiveSegments.Select(static segment => segment.Text)));
    }

    [Fact]
    public void DifferentSeedsProduceDifferentSafeRhythms()
    {
        const string text = "CQ CQ DE XX0TEST XX0TEST TEST TEST K";

        MorseKeyingPlan first = HumanizedCwKeyingPlanner.Create(text, 15, true, 111);
        MorseKeyingPlan second = HumanizedCwKeyingPlanner.Create(text, 15, true, 222);

        Assert.NotEqual(first.EffectiveSegments, second.EffectiveSegments);
        Assert.Equal(first.Text, second.Text);
        Assert.All(first.Events, static item => Assert.True(item.Duration > TimeSpan.Zero));
        Assert.All(second.Events, static item => Assert.True(item.Duration > TimeSpan.Zero));
    }

    [Theory]
    [InlineData(6, "first steps")]
    [InlineData(10, "relaxed on-air pace")]
    [InlineData(15, "comfortable everyday pace")]
    [InlineData(20, "confident intermediate pace")]
    [InlineData(25, "fast experienced pace")]
    [InlineData(30, "high-speed CW")]
    public void DescribesSpeedAsGuidanceRatherThanOperatorGrade(int wpm, string expected)
    {
        Assert.Equal(expected, HumanizedCwKeyingPlanner.DescribeSpeed(wpm));
    }
}
