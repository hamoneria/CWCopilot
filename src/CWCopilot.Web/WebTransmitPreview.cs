namespace CWCopilot.Web;

public sealed record WebTransmitPreview(
    string Text,
    string Morse,
    int WordsPerMinute,
    long FrequencyHz,
    int RfPowerLevel,
    double DurationSeconds,
    string BandName);
