using CWCopilot.Audio.Signal;

namespace CWCopilot.Audio.Analysis;

public static class CwToneAnalyzer
{
    public static CwToneAnalysisResult Analyze(
        ReadOnlySpan<float> interleavedSamples,
        int sampleRate,
        int channels,
        CwToneAnalysisOptions? options = null,
        double? targetToneFrequency = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        options ??= new CwToneAnalysisOptions();
        ValidateOptions(options, sampleRate);

        int completeSampleCount = interleavedSamples.Length - (interleavedSamples.Length % channels);
        float[] mono = DownmixToMono(interleavedSamples[..completeSampleCount], channels);
        AudioSignalStatistics statistics = new();
        statistics.Add(mono);

        double[] frequencies = CreateFrequencies(options);
        double[] accumulatedPower = new double[frequencies.Length];
        int frameLength = Math.Max(1, (int)Math.Round(options.FrameDuration.TotalSeconds * sampleRate));
        float[] windowed = new float[frameLength];
        List<FrameTone> frames = [];

        for (int offset = 0; offset + frameLength <= mono.Length; offset += frameLength)
        {
            PrepareHannWindow(mono.AsSpan(offset, frameLength), windowed);
            double[] amplitudes = new double[frequencies.Length];
            for (int index = 0; index < frequencies.Length; index++)
            {
                double amplitude = GoertzelToneDetector.MeasureAmplitude(
                    windowed,
                    sampleRate,
                    frequencies[index]);
                amplitudes[index] = amplitude;
                accumulatedPower[index] += amplitude * amplitude;
            }

            int strongestIndex = FindSelectedMaximum(amplitudes, frequencies, targetToneFrequency);
            double noiseAmplitude = MedianLocalNoise(
                amplitudes,
                strongestIndex,
                guardRadius: 2,
                outerRadius: 15);
            double snrDb = ToAmplitudeRatioDb(amplitudes[strongestIndex], noiseAmplitude);
            frames.Add(new FrameTone(strongestIndex, snrDb));
        }

        if (frames.Count == 0)
        {
            return new CwToneAnalysisResult(
                sampleRate,
                channels,
                TimeSpan.FromSeconds(mono.Length / (double)sampleRate),
                statistics.GetSnapshot(),
                DominantFrequency: 0,
                DominantToneSnrDb: 0,
                StableToneFrameFraction: 0,
                HasStableTone: false);
        }

        int dominantIndex = FindSelectedMaximum(accumulatedPower, frequencies, targetToneFrequency);
        double[] rootMeanSquareAmplitudes = accumulatedPower
            .Select(power => Math.Sqrt(power / frames.Count))
            .ToArray();
        double overallNoise = MedianLocalNoise(
            rootMeanSquareAmplitudes,
            dominantIndex,
            guardRadius: 2,
            outerRadius: 15);
        double overallSnrDb = ToAmplitudeRatioDb(
            rootMeanSquareAmplitudes[dominantIndex],
            overallNoise);
        int stableFrames = frames.Count(frame =>
            Math.Abs(frame.FrequencyIndex - dominantIndex) <= 2 &&
            frame.SnrDb >= options.MinimumFrameSnrDb);
        double stableFraction = stableFrames / (double)frames.Count;
        bool hasStableTone = stableFraction >= options.MinimumStableFrameFraction &&
            overallSnrDb >= options.MinimumOverallSnrDb;
        bool competingTone = Enumerable.Range(1, frequencies.Length - 2).Any(index =>
            Math.Abs(frequencies[index] - frequencies[dominantIndex]) is >= 40 and < 130 &&
            rootMeanSquareAmplitudes[index] >= rootMeanSquareAmplitudes[dominantIndex] * 0.25 &&
            rootMeanSquareAmplitudes[index] > rootMeanSquareAmplitudes[index - 1] &&
            rootMeanSquareAmplitudes[index] >= rootMeanSquareAmplitudes[index + 1]);

        return new CwToneAnalysisResult(
            sampleRate,
            channels,
            TimeSpan.FromSeconds(mono.Length / (double)sampleRate),
            statistics.GetSnapshot(),
            frequencies[dominantIndex],
            overallSnrDb,
            stableFraction,
            hasStableTone,
            competingTone);
    }

    private static float[] DownmixToMono(ReadOnlySpan<float> samples, int channels)
    {
        float[] mono = new float[samples.Length / channels];
        for (int frame = 0; frame < mono.Length; frame++)
        {
            double sum = 0;
            int first = frame * channels;
            for (int channel = 0; channel < channels; channel++)
            {
                sum += samples[first + channel];
            }

            mono[frame] = (float)(sum / channels);
        }

        return mono;
    }

    private static void PrepareHannWindow(ReadOnlySpan<float> source, Span<float> destination)
    {
        double mean = 0;
        foreach (float sample in source)
        {
            mean += sample;
        }

        mean /= source.Length;
        for (int index = 0; index < source.Length; index++)
        {
            double window = source.Length == 1
                ? 1
                : 0.5 - (0.5 * Math.Cos(2 * Math.PI * index / (source.Length - 1)));
            destination[index] = (float)((source[index] - mean) * window);
        }
    }

    private static double[] CreateFrequencies(CwToneAnalysisOptions options)
    {
        int count = checked((int)Math.Floor(
            (options.MaximumFrequency - options.MinimumFrequency) / options.FrequencyStep) + 1);
        return Enumerable.Range(0, count)
            .Select(index => options.MinimumFrequency + (index * options.FrequencyStep))
            .ToArray();
    }

    private static int IndexOfMaximum(double[] values)
    {
        int result = 0;
        for (int index = 1; index < values.Length; index++)
        {
            if (values[index] > values[result])
            {
                result = index;
            }
        }

        return result;
    }

    private static int FindSelectedMaximum(double[] values, double[] frequencies, double? selected)
    {
        if (selected is null) return IndexOfMaximum(values);
        if (!double.IsFinite(selected.Value) || selected < frequencies[0] || selected > frequencies[^1])
            throw new ArgumentOutOfRangeException(nameof(selected));
        return Enumerable.Range(0, frequencies.Length)
            .Where(index => Math.Abs(frequencies[index] - selected.Value) <= 50)
            .OrderByDescending(index => values[index]).First();
    }

    private static double MedianLocalNoise(
        double[] values,
        int center,
        int guardRadius,
        int outerRadius)
    {
        double[] noise = values
            .Where((_, index) =>
            {
                int distance = Math.Abs(index - center);
                return distance > guardRadius && distance <= outerRadius;
            })
            .Order()
            .ToArray();
        if (noise.Length == 0)
        {
            return 0;
        }

        int middle = noise.Length / 2;
        return noise.Length % 2 == 0
            ? (noise[middle - 1] + noise[middle]) / 2
            : noise[middle];
    }

    private static double ToAmplitudeRatioDb(double signal, double noise) =>
        noise <= 0
            ? signal > 0 ? double.PositiveInfinity : 0
            : 20 * Math.Log10(signal / noise);

    private static void ValidateOptions(CwToneAnalysisOptions options, int sampleRate)
    {
        if (options.MinimumFrequency <= 0 ||
            options.MaximumFrequency <= options.MinimumFrequency ||
            options.MaximumFrequency >= sampleRate / 2d ||
            options.FrequencyStep <= 0 ||
            options.FrameDuration <= TimeSpan.Zero ||
            options.MinimumFrameSnrDb < 0 ||
            options.MinimumOverallSnrDb < 0 ||
            options.MinimumStableFrameFraction is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
    }

    private sealed record FrameTone(int FrequencyIndex, double SnrDb);
}
