namespace CWCopilot.Contracts;

public sealed record LogbookRecord(string Id, DateTimeOffset StartedAtUtc, string Callsign,
    decimal? FrequencyMegahertz, string Mode, string RstSent, string RstReceived, string StationCallsign, string Comment);

public sealed record LogbookPage(int TotalCount, int MatchingCount, int Page, int PageSize,
    bool CanEdit, IReadOnlyList<LogbookRecord> Entries, string StationId = "");

public static class LogbookProtocol
{
    public const string StationHeaderName = "X-CWCopilot-Logbook-Station";
}

public sealed record UpdateLogbookRecordRequest(DateTimeOffset StartedAtUtc, string Callsign,
    decimal? FrequencyMegahertz, string Mode, string RstSent, string RstReceived, string Comment);

public sealed record ImportLogbookRequest(string Content);
public sealed record LogbookChangeResponse(int Changed, int Skipped, int TotalCount, string? BackupId);
public sealed record LogbookBackup(string Id, DateTimeOffset CreatedAtUtc, long SizeBytes);
public sealed record LogbookExport(string Content, int Count);
