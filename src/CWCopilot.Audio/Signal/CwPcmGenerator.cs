using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Audio.Signal;

public static class CwPcmGenerator
{
    public const int SampleRate = 8000;
    public static float[] Generate(string text, int wordsPerMinute, double toneHz = 700)
    {
        MorseKeyingPlan plan = MorseKeyingEncoder.Encode(text, wordsPerMinute);
        return Generate(plan, toneHz);
    }

    public static float[] Generate(MorseKeyingPlan plan, double toneHz = 700, int sampleRate = SampleRate)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 8000);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sampleRate, 192000);
        if (!double.IsFinite(toneHz) || toneHz <= 0 || toneHz >= sampleRate / 2d)
            throw new ArgumentOutOfRangeException(nameof(toneHz));
        if (plan.TotalDuration > TimeSpan.FromSeconds(60)) throw new ArgumentOutOfRangeException(nameof(plan));
        float[] samples = new float[(int)Math.Ceiling(plan.TotalDuration.TotalSeconds * sampleRate)];
        double position = 0;
        foreach (MorseKeyingEvent item in plan.Events)
        {
            int start = (int)Math.Round(position * sampleRate);
            position += item.Duration.TotalSeconds;
            int end = Math.Min(samples.Length, (int)Math.Round(position * sampleRate));
            if (!item.IsKeyDown) continue;
            for (int i = start; i < end; i++)
            {
                double edge = Math.Clamp(Math.Min(i - start, end - 1 - i) / (0.003 * sampleRate), 0, 1);
                samples[i] = (float)(edge * Math.Sin(2 * Math.PI * toneHz * i / sampleRate));
            }
        }
        return samples;
    }
}
