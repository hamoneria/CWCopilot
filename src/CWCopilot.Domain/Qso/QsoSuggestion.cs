namespace CWCopilot.Domain.Qso;

public sealed record QsoSuggestion(
    QsoSuggestionKind Kind,
    string RemoteCallsign,
    string Text,
    bool RequiresConfirmation = true,
    string? Explanation = null);
