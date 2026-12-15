namespace CWCopilot.Web;

public sealed record WebCompletedQso(
    DateTimeOffset StartedAtUtc,
    string Callsign,
    string? RstSent,
    string? RstReceived);
