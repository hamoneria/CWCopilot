using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Diagnostics;

namespace CWCopilot.UnitTests;

public sealed class WaveFileCwDecoderTests
{
    [Fact]
    public void FindsShortMessageInsideLongRecording()
    {
        const int sampleRate = 48_000;
        const int leadingSeconds = 12;
        string path = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-windowed-decode-{Guid.NewGuid():N}.wav");
        float[] message = CwAudioDecoderTests.CreateCwAudio(
            "XX0TEST",
            sampleRate,
            wordsPerMinute: 18,
            toneFrequency: 800);
        float[] samples = new float[(sampleRate * 30) + message.Length];
        message.CopyTo(samples, sampleRate * leadingSeconds);

        try
        {
            FloatWaveFileWriter.Write(path, sampleRate, channels: 1, samples);

            CwAudioDecodeResult result = WaveFileCwDecoder.Decode(path);

            Assert.True(result.HasCwSignal);
            Assert.Equal("XX0TEST", result.Text);
            Assert.Equal(TimeSpan.FromSeconds(10), result.StartOffset);
            Assert.InRange(result.WordsPerMinute, 16, 20);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
