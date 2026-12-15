using CWCopilot.Audio.Analysis;

namespace CWCopilot.UnitTests;

public sealed class CwStreamingDecoderTests
{
    [Fact]
    public void EmitsOneBestMessageFromOverlappingWindows()
    {
        const int sampleRate = 48_000;
        const int leadingSeconds = 12;
        float[] message = CwAudioDecoderTests.CreateCwAudio(
            "XX0TEST",
            sampleRate,
            wordsPerMinute: 18,
            toneFrequency: 800);
        float[] stream = new float[(sampleRate * 30) + message.Length];
        message.CopyTo(stream, sampleRate * leadingSeconds);
        CwStreamingDecoder decoder = new(sampleRate, channels: 1);
        List<CwAudioDecodeResult> results = [];

        const int blockFrames = sampleRate * 3;
        for (int offset = 0; offset < stream.Length; offset += blockFrames)
        {
            int count = Math.Min(blockFrames, stream.Length - offset);
            results.AddRange(decoder.Push(stream.AsSpan(offset, count)));
        }

        results.AddRange(decoder.Complete());

        CwAudioDecodeResult result = Assert.Single(results);
        Assert.Equal("XX0TEST", result.Text);
        Assert.Equal(TimeSpan.FromSeconds(10), result.StartOffset);
        Assert.InRange(result.WordsPerMinute, 16, 20);
        Assert.True(decoder.Statistics.WindowsAnalyzed > 0);
        Assert.True(decoder.Statistics.StableToneWindows > 0);
        Assert.True(decoder.Statistics.KeyedEnvelopeWindows > 0);
        Assert.True(decoder.Statistics.DecodedCandidateWindows > 0);
    }

    [Fact]
    public void RejectsIncompleteInterleavedFrame()
    {
        CwStreamingDecoder decoder = new(sampleRate: 48_000, channels: 2);

        Assert.Throws<ArgumentException>(() => decoder.Push([0f]));
    }

    [Fact]
    public void CountsStableUnkeyedToneWithoutReportingDecodedCandidate()
    {
        const int sampleRate = 48_000;
        float[] samples = new float[sampleRate * 15];
        for (int index = 0; index < samples.Length; index++)
        {
            samples[index] = (float)(0.4 * Math.Sin(2 * Math.PI * 700 * index / sampleRate));
        }

        CwStreamingDecoder decoder = new(sampleRate, channels: 1);
        Assert.Empty(decoder.Push(samples));

        Assert.True(decoder.Statistics.StableToneWindows > 0);
        Assert.Equal(0, decoder.Statistics.KeyedEnvelopeWindows);
        Assert.Equal(0, decoder.Statistics.DecodedCandidateWindows);
    }
}
