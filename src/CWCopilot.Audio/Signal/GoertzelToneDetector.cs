namespace CWCopilot.Audio.Signal;

public static class GoertzelToneDetector
{
    public static double MeasureAmplitude(
        ReadOnlySpan<float> samples,
        int sampleRate,
        double targetFrequency)
    {
        if (samples.IsEmpty)
        {
            return 0;
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (targetFrequency <= 0 || targetFrequency >= sampleRate / 2d)
        {
            throw new ArgumentOutOfRangeException(nameof(targetFrequency));
        }

        double coefficient = 2d * Math.Cos(2d * Math.PI * targetFrequency / sampleRate);
        double previous = 0;
        double previousPrevious = 0;

        foreach (float sample in samples)
        {
            double current = sample + (coefficient * previous) - previousPrevious;
            previousPrevious = previous;
            previous = current;
        }

        double power =
            (previous * previous) +
            (previousPrevious * previousPrevious) -
            (coefficient * previous * previousPrevious);
        return 2d * Math.Sqrt(Math.Max(0, power)) / samples.Length;
    }
}

