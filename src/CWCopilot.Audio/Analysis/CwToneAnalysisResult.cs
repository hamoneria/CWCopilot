using CWCopilot.Audio.Signal;

namespace CWCopilot.Audio.Analysis;

public sealed record CwToneAnalysisResult(
    int SampleRate,
    int Channels,
    TimeSpan Duration,
    AudioSignalSnapshot Signal,
    double DominantFrequency,
    double DominantToneSnrDb,
    double StableToneFrameFraction,
    bool HasStableTone,
    bool HasCompetingTone = false);
