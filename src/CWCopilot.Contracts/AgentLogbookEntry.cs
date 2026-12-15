namespace CWCopilot.Contracts;

public sealed record AgentLogbookEntry(
    DateTimeOffset StartedAtUtc,
    string Callsign,
    decimal? FrequencyMegahertz,
    string? Mode,
    string? RstSent,
    string? RstReceived);
