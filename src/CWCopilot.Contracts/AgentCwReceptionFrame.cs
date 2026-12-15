namespace CWCopilot.Contracts;

// Предварительное распознавание для отображения. Робот реагирует только на CwDecoded.
public sealed record AgentCwReceptionFrame(
    IReadOnlyList<AgentCwReceptionSignal> Signals,
    double? SelectedToneFrequencyHz,
    bool AutomaticToneTracking);

public sealed record AgentCwReceptionSignal(
    double ToneFrequencyHz,
    string Text,
    string Morse,
    double Confidence,
    bool IsKeyDown,
    bool IsSelected,
    double WordsPerMinute,
    float[]? Envelope = null,
    int EnvelopeSampleDurationMilliseconds = 10);

public sealed record AgentCwReceptionSettings(
    double? SelectedToneFrequencyHz = null,
    bool AutomaticToneTracking = true,
    int MaximumSignals = 3);
