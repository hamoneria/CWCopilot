using NAudio.Wave;

namespace CWCopilot.Audio.Analysis;

public static class WaveFileCwStreamDecoder
{
    private static readonly TimeSpan DefaultBlockDuration = TimeSpan.FromSeconds(1);

    public static IReadOnlyList<CwAudioDecodeResult> Decode(
        string waveFilePath,
        TimeSpan? blockDuration = null,
        double? targetToneFrequency = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(waveFilePath);
        TimeSpan actualBlockDuration = blockDuration ?? DefaultBlockDuration;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(actualBlockDuration, TimeSpan.Zero);

        using AudioFileReader reader = new(waveFilePath);
        int blockSamples = checked((int)Math.Round(
            actualBlockDuration.TotalSeconds *
            reader.WaveFormat.SampleRate *
            reader.WaveFormat.Channels));
        float[] buffer = new float[blockSamples];
        CwStreamingDecoder decoder = new(
            reader.WaveFormat.SampleRate,
            reader.WaveFormat.Channels,
            new CwStreamingDecoderOptions { EmitOnSilence = true })
        { TargetToneFrequency = targetToneFrequency };
        List<CwAudioDecodeResult> results = [];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.AddRange(decoder.Push(buffer.AsSpan(0, read)));
        }

        results.AddRange(decoder.Complete());
        return results;
    }
}
