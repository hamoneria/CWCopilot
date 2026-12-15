namespace CWCopilot.Contracts;

public sealed record AppendQsoLogRequest(
    DateTimeOffset StartedAtUtc,
    string Callsign,
    long FrequencyHz,
    string? RstSent = null,
    string? RstReceived = null);
