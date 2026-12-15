namespace CWCopilot.Audio.Signal;

public sealed record AudioSignalSnapshot(
    long SampleCount,
    float Peak,
    double Rms,
    long ClippedSampleCount)
{
    public double PeakDbfs => ToDbfs(Peak);

    public double RmsDbfs => ToDbfs(Rms);

    public double ClippedPercent => SampleCount == 0
        ? 0
        : ClippedSampleCount * 100d / SampleCount;

    private static double ToDbfs(double amplitude) =>
        amplitude <= 0 ? double.NegativeInfinity : 20d * Math.Log10(amplitude);
}

