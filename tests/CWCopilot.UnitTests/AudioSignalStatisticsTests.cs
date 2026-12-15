using CWCopilot.Audio.Signal;

namespace CWCopilot.UnitTests;

public sealed class AudioSignalStatisticsTests
{
    [Fact]
    public void SnapshotCalculatesPeakRmsAndClipping()
    {
        AudioSignalStatistics statistics = new();

        statistics.Add([0f, 0.5f, -0.5f, 1f]);
        AudioSignalSnapshot snapshot = statistics.GetSnapshot();

        Assert.Equal(4, snapshot.SampleCount);
        Assert.Equal(1f, snapshot.Peak);
        Assert.Equal(Math.Sqrt(0.375), snapshot.Rms, precision: 10);
        Assert.Equal(1, snapshot.ClippedSampleCount);
        Assert.Equal(25d, snapshot.ClippedPercent);
    }
}

