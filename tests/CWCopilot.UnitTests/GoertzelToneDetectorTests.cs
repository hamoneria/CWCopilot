using CWCopilot.Audio.Signal;

namespace CWCopilot.UnitTests;

public sealed class GoertzelToneDetectorTests
{
    [Fact]
    public void MeasureAmplitudeDetectsTargetToneAndRejectsOffFrequency()
    {
        const int sampleRate = 48_000;
        float[] samples = Enumerable.Range(0, 4_800)
            .Select(index => (float)Math.Sin(2d * Math.PI * 700d * index / sampleRate))
            .ToArray();

        double target = GoertzelToneDetector.MeasureAmplitude(samples, sampleRate, 700);
        double offFrequency = GoertzelToneDetector.MeasureAmplitude(samples, sampleRate, 1_200);

        Assert.InRange(target, 0.99, 1.01);
        Assert.InRange(offFrequency, 0, 0.01);
    }
}
