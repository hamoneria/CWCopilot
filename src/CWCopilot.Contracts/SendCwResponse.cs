namespace CWCopilot.Contracts;

public sealed record SendCwResponse(
    bool Accepted,
    int CharacterCount,
    int WordsPerMinute,
    bool RadioStateRestored,
    DateTimeOffset CompletedAtUtc,
    bool? ReceptionReady = null,
    string? ReceptionWarning = null);
