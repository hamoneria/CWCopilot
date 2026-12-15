using CWCopilot.Audio.Analysis;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.UnitTests;

public sealed class CwAudioDecoderTests
{
    [Fact]
    public void DecodesSyntheticCwInNoise()
    {
        const int sampleRate = 48_000;
        const double wordsPerMinute = 18;
        float[] samples = CreateCwAudio("CQ TEST", sampleRate, wordsPerMinute, toneFrequency: 700);

        CwAudioDecodeResult result = CwAudioDecoder.Decode(samples, sampleRate, channels: 1);

        Assert.True(result.HasCwSignal);
        Assert.Equal("CQ TEST", result.Text);
        Assert.InRange(result.ToneFrequency, 690, 710);
        Assert.InRange(result.WordsPerMinute, 16, 20);
    }

    [Fact]
    public void RejectsNoiseWithoutProducingText()
    {
        const int sampleRate = 48_000;
        Random random = new(91);
        float[] samples = Enumerable.Range(0, sampleRate * 3)
            .Select(_ => (float)((random.NextDouble() * 2 - 1) * 0.02))
            .ToArray();

        CwAudioDecodeResult result = CwAudioDecoder.Decode(samples, sampleRate, channels: 1);

        Assert.False(result.HasCwSignal);
        Assert.Empty(result.Text);
    }

    internal static float[] CreateCwAudio(
        string text,
        int sampleRate,
        double wordsPerMinute,
        double toneFrequency)
    {
        int unitSamples = (int)Math.Round(sampleRate * 1.2 / wordsPerMinute);
        List<float> samples = [];
        AppendSilence(samples, units: 7, unitSamples);
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int wordIndex = 0; wordIndex < words.Length; wordIndex++)
        {
            string word = words[wordIndex];
            for (int characterIndex = 0; characterIndex < word.Length; characterIndex++)
            {
                Assert.True(MorseAlphabet.TryEncode(word[characterIndex], out string? pattern));
                for (int symbolIndex = 0; symbolIndex < pattern!.Length; symbolIndex++)
                {
                    AppendTone(
                        samples,
                        pattern[symbolIndex] == '.' ? 1 : 3,
                        unitSamples,
                        sampleRate,
                        toneFrequency);
                    if (symbolIndex < pattern.Length - 1)
                    {
                        AppendSilence(samples, units: 1, unitSamples);
                    }
                }

                if (characterIndex < word.Length - 1)
                {
                    AppendSilence(samples, units: 3, unitSamples);
                }
            }

            if (wordIndex < words.Length - 1)
            {
                AppendSilence(samples, units: 7, unitSamples);
            }
        }

        AppendSilence(samples, units: 7, unitSamples);
        Random random = new(17);
        for (int index = 0; index < samples.Count; index++)
        {
            samples[index] += (float)((random.NextDouble() * 2 - 1) * 0.005);
        }

        return samples.ToArray();
    }

    private static void AppendTone(
        List<float> samples,
        int units,
        int unitSamples,
        int sampleRate,
        double frequency)
    {
        int count = units * unitSamples;
        int startIndex = samples.Count;
        for (int index = 0; index < count; index++)
        {
            double phase = 2 * Math.PI * frequency * (startIndex + index) / sampleRate;
            samples.Add((float)(0.15 * Math.Sin(phase)));
        }
    }

    private static void AppendSilence(List<float> samples, int units, int unitSamples) =>
        samples.AddRange(Enumerable.Repeat(0f, units * unitSamples));
}
