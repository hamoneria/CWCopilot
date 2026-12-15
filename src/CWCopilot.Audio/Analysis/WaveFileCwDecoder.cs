using NAudio.Wave;

namespace CWCopilot.Audio.Analysis;

public static class WaveFileCwDecoder
{
    private static readonly TimeSpan DefaultWindowDuration = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultWindowStep = TimeSpan.FromSeconds(5);

    public static CwAudioDecodeResult Decode(string waveFilePath)
    {
        WaveSamples wave = ReadWave(waveFilePath);
        TimeSpan duration = TimeSpan.FromSeconds(
            wave.Samples.Length / (double)(wave.SampleRate * wave.Channels));
        if (duration <= DefaultWindowDuration * 2)
        {
            return CwAudioDecoder.Decode(wave.Samples, wave.SampleRate, wave.Channels);
        }

        List<CwAudioDecodeCandidate> candidates = Scan(
            wave,
            DefaultWindowDuration,
            DefaultWindowStep);
        CwAudioDecodeCandidate? best = candidates
            .OrderByDescending(static candidate => CountKnownCharacters(candidate.Result.Text))
            .ThenByDescending(static candidate => candidate.Result.Text.Length)
            .ThenByDescending(static candidate => candidate.Result.EnvelopeContrastDb)
            .FirstOrDefault();
        return best?.Result ??
            CwAudioDecoder.Decode(wave.Samples, wave.SampleRate, wave.Channels);
    }

    public static IReadOnlyList<CwAudioDecodeCandidate> Scan(
        string waveFilePath,
        TimeSpan? windowDuration = null,
        TimeSpan? windowStep = null) =>
        Scan(
            ReadWave(waveFilePath),
            windowDuration ?? DefaultWindowDuration,
            windowStep ?? DefaultWindowStep);

    private static List<CwAudioDecodeCandidate> Scan(
        WaveSamples wave,
        TimeSpan windowDuration,
        TimeSpan windowStep)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(windowDuration, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(windowStep, TimeSpan.Zero);
        int windowFrames = checked((int)Math.Round(windowDuration.TotalSeconds * wave.SampleRate));
        int stepFrames = checked((int)Math.Round(windowStep.TotalSeconds * wave.SampleRate));
        int totalFrames = wave.Samples.Length / wave.Channels;
        int windowSamples = checked(windowFrames * wave.Channels);
        List<CwAudioDecodeCandidate> candidates = [];
        for (int startFrame = 0; startFrame < totalFrames; startFrame += stepFrames)
        {
            int availableFrames = Math.Min(windowFrames, totalFrames - startFrame);
            if (availableFrames < Math.Min(windowFrames, wave.SampleRate * 2))
            {
                break;
            }

            int startSample = checked(startFrame * wave.Channels);
            int sampleCount = Math.Min(windowSamples, checked(availableFrames * wave.Channels));
            CwAudioDecodeResult result = CwAudioDecoder.Decode(
                wave.Samples.AsSpan(startSample, sampleCount),
                wave.SampleRate,
                wave.Channels);
            if (!result.HasCwSignal)
            {
                continue;
            }

            TimeSpan startOffset = TimeSpan.FromSeconds(startFrame / (double)wave.SampleRate);
            TimeSpan actualDuration = TimeSpan.FromSeconds(availableFrames / (double)wave.SampleRate);
            result = result with { StartOffset = startOffset };
            candidates.Add(new CwAudioDecodeCandidate(startOffset, actualDuration, result));
        }

        return candidates;
    }

    private static WaveSamples ReadWave(string waveFilePath)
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

        return new WaveSamples(
            samples.ToArray(),
            reader.WaveFormat.SampleRate,
            reader.WaveFormat.Channels);
    }

    private static int CountKnownCharacters(string text) =>
        text.Count(static character => character != '?' && !char.IsWhiteSpace(character));

    private sealed record WaveSamples(float[] Samples, int SampleRate, int Channels);
}
