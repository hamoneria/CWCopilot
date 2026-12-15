namespace CWCopilot.Contracts;

public sealed record StopResponse(
    bool Accepted,
    long StatusRevision,
    DateTimeOffset TimestampUtc);
