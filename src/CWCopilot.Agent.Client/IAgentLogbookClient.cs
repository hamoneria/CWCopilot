using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public interface IAgentLogbookClient
{
    Task<LogbookPage> SearchLogbookAsync(string search = "", int page = 1, int pageSize = 100, CancellationToken cancellationToken = default);
    Task<LogbookChangeResponse> UpdateLogbookRecordAsync(string id, UpdateLogbookRecordRequest request, string? stationId = null, CancellationToken cancellationToken = default);
    Task<LogbookChangeResponse> DeleteLogbookRecordAsync(string id, string? stationId = null, CancellationToken cancellationToken = default);
    Task<LogbookChangeResponse> ImportLogbookAsync(string content, string? stationId = null, CancellationToken cancellationToken = default);
    Task<LogbookExport> ExportLogbookAsync(string search = "", string? stationId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LogbookBackup>> GetLogbookBackupsAsync(string? stationId = null, CancellationToken cancellationToken = default);
    Task<LogbookBackup> CreateLogbookBackupAsync(string? stationId = null, CancellationToken cancellationToken = default);
    Task<LogbookChangeResponse> RestoreLogbookBackupAsync(string id, string? stationId = null, CancellationToken cancellationToken = default);
}

