using NAudio.Wave;

namespace CWCopilot.Audio.Diagnostics;

public static class FloatWaveFileWriter
{
    public static void Write(
        string waveFilePath,
        int sampleRate,
        int channels,
        float[] samples)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(waveFilePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentNullException.ThrowIfNull(samples);

        string? directory = Path.GetDirectoryName(waveFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        WaveFormat format = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        using WaveFileWriter writer = new(waveFilePath, format);
        writer.WriteSamples(samples, 0, samples.Length);
    }
}
