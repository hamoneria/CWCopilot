namespace CWCopilot.Audio.Analysis;

public sealed record AudioVisualizationAnalysis(
    double RmsDbfs,
    double PeakDbfs,
    double MinimumFrequencyHz,
    double MaximumFrequencyHz,
    double[] SpectrumDbfs);

public static class AudioVisualizationAnalyzer
{
    public const int DefaultSpectrumBins = 64;
    public const double DefaultMaximumFrequencyHz = 3_000;
    private const double MinimumDbfs = -100;
    private const int MaximumAnalysisFrames = 2_048;

    public static AudioVisualizationAnalysis Analyze(
        ReadOnlySpan<float> samples,
        int sampleRate,
        int channels,
        int spectrumBins = DefaultSpectrumBins,
        double maximumFrequencyHz = DefaultMaximumFrequencyHz)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        if (spectrumBins is < 16 or > 256)
        {
            throw new ArgumentOutOfRangeException(nameof(spectrumBins));
        }
        if (maximumFrequencyHz <= 0 || maximumFrequencyHz > sampleRate / 2d)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumFrequencyHz));
        }

        if (samples.IsEmpty)
        {
            return new AudioVisualizationAnalysis(
                MinimumDbfs,
                MinimumDbfs,
                0,
                maximumFrequencyHz,
                Enumerable.Repeat(MinimumDbfs, spectrumBins).ToArray());
        }

        double sumSquares = 0;
        double peak = 0;
        foreach (float sample in samples)
        {
            double absolute = Math.Abs(sample);
            sumSquares += sample * (double)sample;
            peak = Math.Max(peak, absolute);
        }

        int availableFrames = samples.Length / channels;
        int analysisFrames = Math.Min(availableFrames, MaximumAnalysisFrames);
        double[] mono = new double[analysisFrames];
        int firstFrame = availableFrames - analysisFrames;
        for (int frame = 0; frame < analysisFrames; frame++)
        {
            int source = (firstFrame + frame) * channels;
            double sum = 0;
            for (int channel = 0; channel < channels; channel++)
            {
                sum += samples[source + channel];
            }
            mono[frame] = sum / channels;
        }

        double[] spectrum = CalculateSpectrum(
            mono,
            sampleRate,
            spectrumBins,
            maximumFrequencyHz);
        return new AudioVisualizationAnalysis(
            ToDbfs(Math.Sqrt(sumSquares / samples.Length)),
            ToDbfs(peak),
            0,
            maximumFrequencyHz,
            spectrum);
    }

    private static double[] CalculateSpectrum(
        double[] mono,
        int sampleRate,
        int spectrumBins,
        double maximumFrequencyHz)
    {
        double[] result = new double[spectrumBins];
        if (mono.Length < 2)
        {
            Array.Fill(result, MinimumDbfs);
            return result;
        }

        double windowSum = 0;
        double[] windowed = new double[mono.Length];
        for (int index = 0; index < mono.Length; index++)
        {
            double window = 0.5 -
                (0.5 * Math.Cos(2 * Math.PI * index / (mono.Length - 1)));
            windowed[index] = mono[index] * window;
            windowSum += window;
        }

        for (int bin = 0; bin < spectrumBins; bin++)
        {
            double frequency = maximumFrequencyHz * bin / (spectrumBins - 1d);
            double coefficient = 2 * Math.Cos(2 * Math.PI * frequency / sampleRate);
            double previous = 0;
            double previousPrevious = 0;
            for (int index = 0; index < windowed.Length; index++)
            {
                double current = windowed[index] + coefficient * previous - previousPrevious;
                previousPrevious = previous;
                previous = current;
            }
            double power = previous * previous + previousPrevious * previousPrevious - coefficient * previous * previousPrevious;
            // В нулевом бине рекуррентная формула теряет точность при вычитании больших значений.
            double magnitude = 2 * (bin == 0 ? Math.Abs(windowed.Sum()) : Math.Sqrt(Math.Max(0, power))) /
                Math.Max(windowSum, double.Epsilon);
            result[bin] = ToDbfs(magnitude);
        }

        return result;
    }

    private static double ToDbfs(double amplitude) =>
        Math.Clamp(20 * Math.Log10(Math.Max(amplitude, 1e-6)), MinimumDbfs, 0);
}
