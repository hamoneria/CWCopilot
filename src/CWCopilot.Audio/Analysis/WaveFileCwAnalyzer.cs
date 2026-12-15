using NAudio.Wave;

namespace CWCopilot.Audio.Analysis;

public static class WaveFileCwAnalyzer
{
    public static CwToneAnalysisResult Analyze(
        string waveFilePath,
        CwToneAnalysisOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(waveFilePath);
        using AudioFileReader reader = new(waveFilePath);
        List<float> samples = [];
        float[] buffer = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            samples.AddRange(buffer.AsSpan(0, read));
        }

        return CwToneAnalyzer.Analyze(
            samples.ToArray(),
            reader.WaveFormat.SampleRate,
            reader.WaveFormat.Channels,
            options);
    }
}
