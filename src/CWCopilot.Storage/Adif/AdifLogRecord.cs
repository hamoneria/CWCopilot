namespace CWCopilot.Storage.Adif;

public sealed record AdifLogRecord(
    DateTimeOffset StartedAtUtc,
    string Callsign,
    decimal? FrequencyMegahertz,
    string? Mode,
    string? RstSent,
    string? RstReceived);
