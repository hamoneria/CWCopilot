using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Audio.Analysis;

public sealed record CwAudioDecodeResult(
    bool HasCwSignal,
    string Text,
    double ToneFrequency,
    double WordsPerMinute,
    double EnvelopeContrastDb,
    IReadOnlyList<MorseKeyingEvent> KeyingEvents,
    CwToneAnalysisResult ToneAnalysis,
    TimeSpan StartOffset = default,
    double Confidence = 1);
