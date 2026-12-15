using CWCopilot.Desktop.ViewModels;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.UnitTests;

public sealed class CwTransmitVisualizationPlanTests
{
    [Fact]
    public void UsesTheSameDurationAndMorseAsHardwareKeyingPlan()
    {
        const string text = "CQ DE XX0TEST K";
        const int wordsPerMinute = 20;

        CwTransmitVisualizationPlan visualization =
            CwTransmitVisualizationPlan.Create(text, wordsPerMinute);
        MorseKeyingPlan keying = MorseKeyingEncoder.Encode(text, wordsPerMinute);

        Assert.Equal(keying.Text, visualization.Text);
        Assert.Equal(keying.TotalDuration, visualization.TotalDuration);
        Assert.Equal(MorseAlphabet.EncodeText(text), visualization.Morse);
    }

    [Fact]
    public void ProgressivelyMovesTextAndMorseFromPendingToCompleted()
    {
        CwTransmitVisualizationPlan plan = CwTransmitVisualizationPlan.Create("ET E", 20);

        CwTransmitVisualizationFrame first = plan.GetFrame(TimeSpan.Zero);
        CwTransmitVisualizationFrame middle = plan.GetFrame(TimeSpan.FromMilliseconds(60));
        CwTransmitVisualizationFrame last = plan.GetFrame(TimeSpan.MaxValue);

        Assert.Equal(string.Empty, first.TextCompleted);
        Assert.Equal("E", first.TextCurrent);
        Assert.Equal(".", first.MorseCurrent);
        Assert.Equal("E", middle.TextCompleted);
        Assert.True(middle.ProgressPercent > 0);
        Assert.Equal("ET E", last.TextCompleted);
        Assert.Equal(string.Empty, last.TextCurrent);
        Assert.Equal(100, last.ProgressPercent);
        Assert.EndsWith(".", last.MorseCompleted, StringComparison.Ordinal);
    }

    [Fact]
    public void HumanizedVisualizationUsesTheExactHardwarePlanDuration()
    {
        const string text = "CQ CQ DE XX0TEST K";
        const int seed = 7421;
        MorseKeyingPlan keying = HumanizedCwKeyingPlanner.Create(text, 10, true, seed);

        CwTransmitVisualizationPlan visualization =
            CwTransmitVisualizationPlan.Create(text, 10, true, seed);

        Assert.Equal(keying.TotalDuration, visualization.TotalDuration);
        Assert.Equal(keying.Text, visualization.Text);
        Assert.Equal(100, visualization.GetFrame(TimeSpan.MaxValue).ProgressPercent);
    }
}
