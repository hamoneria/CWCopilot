namespace CWCopilot.Contracts;

public sealed record AgentAudioVisualizationFrame(
    double RmsDbfs,
    double PeakDbfs,
    double MinimumFrequencyHz,
    double MaximumFrequencyHz,
    double[] SpectrumDbfs);
