namespace CWCopilot.Contracts;

public sealed record AgentDecodedCwMessage(
    string Text,
    double ToneFrequencyHz,
    double WordsPerMinute,
    double EnvelopeContrastDb,
    long? RadioFrequencyHz = null,
    double Confidence = 1);
