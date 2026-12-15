using CWCopilot.Audio.Analysis;

namespace CWCopilot.UnitTests;

public sealed class AudioVisualizationAnalyzerTests
{
    [Fact]
    public void FindsSyntheticCwToneAndReportsLevels()
    {
        const int sampleRate = 48_000;
        const double toneHz = 700;
        float[] samples = new float[sampleRate / 10];
        for (int index = 0; index < samples.Length; index++)
        {
            samples[index] = (float)(0.25 * Math.Sin(2 * Math.PI * toneHz * index / sampleRate));
        }

        AudioVisualizationAnalysis result = AudioVisualizationAnalyzer.Analyze(
            samples,
            sampleRate,
            channels: 1);

        Assert.Equal(AudioVisualizationAnalyzer.DefaultSpectrumBins, result.SpectrumDbfs.Length);
        Assert.InRange(result.RmsDbfs, -16, -14);
        Assert.InRange(result.PeakDbfs, -13, -11);
        int strongestBin = Array.IndexOf(result.SpectrumDbfs, result.SpectrumDbfs.Max());
        double strongestFrequency = result.MaximumFrequencyHz * strongestBin /
            (result.SpectrumDbfs.Length - 1d);
        Assert.InRange(strongestFrequency, 650, 750);
    }

    [Fact]
    public void RejectsSpectrumAboveNyquist()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioVisualizationAnalyzer.Analyze(
                new float[100],
                sampleRate: 4_000,
                channels: 1,
                maximumFrequencyHz: 3_000));
    }
}
