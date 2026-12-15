using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Diagnostics;

namespace CWCopilot.UnitTests;

public sealed class FloatWaveFileWriterTests
{
    [Fact]
    public void WrittenFloatWaveCanBeAnalyzed()
    {
        const int sampleRate = 48_000;
        string path = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-float-wave-{Guid.NewGuid():N}.wav");
        float[] samples = Enumerable.Range(0, sampleRate)
            .Select(index => (float)(0.1 * Math.Sin(2 * Math.PI * 700 * index / sampleRate)))
            .ToArray();

        try
        {
            FloatWaveFileWriter.Write(path, sampleRate, channels: 1, samples);

            CwToneAnalysisResult result = WaveFileCwAnalyzer.Analyze(path);

            Assert.True(result.HasStableTone);
            Assert.InRange(result.DominantFrequency, 690, 710);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
