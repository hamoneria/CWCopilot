using CWCopilot.Contracts;

namespace CWCopilot.SimulatorHost;

internal static class SyntheticAudioVisualization
{
    private const int SpectrumBins = 96;
    private const double MinimumFrequencyHz = 300;
    private const double MaximumFrequencyHz = 1_200;

    public static AgentAudioVisualizationFrame Create(
        long frameSequence,
        bool signalActive,
        double signalEnvelope,
        double toneFrequencyHz,
        bool collision)
    {
        double phase = frameSequence * 0.137;
        double envelope = Math.Clamp(signalEnvelope, 0, 1);
        double noiseRipple =
            (Math.Sin(phase * 0.73) * 0.9) +
            (Math.Sin((phase * 0.29) + 1.7) * 0.55);
        double idleRms = -54 + noiseRipple;
        double rms = idleRms + (envelope * 29);
        double peak = -42 + (envelope * 33);
        if (signalActive && envelope < 0.02)
        {
            rms += 1.2;
            peak += 1.5;
        }

        double toneBin = FrequencyToBin(toneFrequencyHz);
        double collisionBin = FrequencyToBin(
            Math.Clamp(toneFrequencyHz + 125, MinimumFrequencyHz, MaximumFrequencyHz));
        double[] spectrum = new double[SpectrumBins];
        for (int index = 0; index < spectrum.Length; index++)
        {
            double slowNoise =
                (Math.Sin((index * 1.618) + phase) * 1.5) +
                (Math.Sin((index * 0.413) - (phase * 0.61)) * 1.1) +
                (Math.Sin((index * 0.071) + (phase * 0.23)) * 0.8);
            double floor = -82 + slowNoise;
            double primary = Gaussian(index, toneBin, 1.35) * envelope * 67;
            double shoulder = Gaussian(index, toneBin, 3.8) * envelope * 8;
            double interference = collision
                ? Gaussian(index, collisionBin, 2.1) *
                    Math.Max(0.28, envelope) * 54
                : 0;
            spectrum[index] = Math.Clamp(
                floor + primary + shoulder + interference,
                -90,
                -3);
        }

        return new AgentAudioVisualizationFrame(
            Math.Clamp(rms, -90, 0),
            Math.Clamp(peak, -90, 0),
            MinimumFrequencyHz,
            MaximumFrequencyHz,
            spectrum);
    }

    private static double FrequencyToBin(double frequencyHz) => Math.Clamp(
        ((frequencyHz - MinimumFrequencyHz) /
            (MaximumFrequencyHz - MinimumFrequencyHz)) *
        (SpectrumBins - 1),
        0,
        SpectrumBins - 1);

    private static double Gaussian(
        double value,
        double center,
        double width)
    {
        double distance = (value - center) / width;
        return Math.Exp(-(distance * distance));
    }
}
