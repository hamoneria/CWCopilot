namespace CWCopilot.Audio.Analysis;

public sealed record CwStreamingDecoderStatistics(
    int WindowsAnalyzed,
    int StableToneWindows,
    int KeyedEnvelopeWindows,
    int DecodedCandidateWindows,
    double MaximumToneSnrDb,
    double MaximumStableToneFraction,
    double MaximumEnvelopeContrastDb);
