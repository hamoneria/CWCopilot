using CWCopilot.Audio.Analysis;

namespace CWCopilot.UnitTests;

public sealed class CwToneAnalyzerTests
{
    [Fact]
    public void DetectsKeyedCwToneInNoise()
    {
        const int sampleRate = 48_000;
        float[] samples = CreateNoise(sampleRate * 2, amplitude: 0.005f, seed: 42);
        for (int index = 0; index < samples.Length; index++)
        {
            bool keyDown = index / (sampleRate / 5) % 2 == 0;
            if (keyDown)
            {
                samples[index] += (float)(0.1 * Math.Sin(2 * Math.PI * 700 * index / sampleRate));
            }
        }

        CwToneAnalysisResult result = CwToneAnalyzer.Analyze(samples, sampleRate, channels: 1);

        Assert.True(result.HasStableTone);
        Assert.InRange(result.DominantFrequency, 690, 710);
        Assert.InRange(result.StableToneFrameFraction, 0.35, 0.65);
        Assert.True(result.DominantToneSnrDb > 15);
    }

    [Fact]
    public void DoesNotReportStableToneForNoise()
    {
        const int sampleRate = 48_000;
        float[] samples = CreateNoise(sampleRate * 2, amplitude: 0.02f, seed: 73);

        CwToneAnalysisResult result = CwToneAnalyzer.Analyze(samples, sampleRate, channels: 1);

        Assert.False(result.HasStableTone);
        Assert.True(result.StableToneFrameFraction < 0.1);
    }

    private static float[] CreateNoise(int count, float amplitude, int seed)
    {
        Random random = new(seed);
        return Enumerable.Range(0, count)
            .Select(_ => (float)((random.NextDouble() * 2 - 1) * amplitude))
            .ToArray();
    }
}
