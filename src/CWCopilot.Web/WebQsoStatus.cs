using CWCopilot.Domain.Qso;

namespace CWCopilot.Web;

public sealed record WebQsoStatus(
    bool Enabled,
    long Revision,
    QsoPhase Phase,
    string? RemoteCallsign,
    string? LastReceivedText,
    WebQsoSuggestion? Suggestion,
    string Explanation);

public sealed record WebQsoSuggestion(
    long Revision,
    QsoSuggestionKind Kind,
    string Text,
    string Explanation);
