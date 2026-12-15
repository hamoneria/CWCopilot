namespace CWCopilot.Web;

public sealed record WebTransmitRequest(
    string Text,
    int WordsPerMinute,
    long FrequencyHz,
    int RfPowerLevel,
    bool Confirmed = false,
    long? QsoSuggestionRevision = null);
