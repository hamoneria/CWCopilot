namespace CWCopilot.Audio.Analysis;

public sealed record CwToneAnalysisOptions
{
    public double MinimumFrequency { get; init; } = 300;

    public double MaximumFrequency { get; init; } = 1_200;

    public double FrequencyStep { get; init; } = 10;

    public TimeSpan FrameDuration { get; init; } = TimeSpan.FromMilliseconds(80);

    public double MinimumFrameSnrDb { get; init; } = 10;

    public double MinimumOverallSnrDb { get; init; } = 8;

    public double MinimumStableFrameFraction { get; init; } = 0.1;
}
