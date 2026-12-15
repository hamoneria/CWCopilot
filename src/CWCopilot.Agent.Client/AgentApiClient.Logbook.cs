using System.Globalization;
using System.Net.Http.Json;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public sealed partial class AgentApiClient
{
    private const string LogbookManagementPath = "api/v1/logbook/manage";
    private string? _logbookStationId;

    public async Task<LogbookPage> SearchLogbookAsync(string search = "", int page = 1, int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        LogbookPage result = await GetRequiredAsync<LogbookPage>(
        LogbookManagementPath + "/entries?search=" + Uri.EscapeDataString(search) + "&page=" +
        page.ToString(CultureInfo.InvariantCulture) + "&pageSize=" + pageSize.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        _logbookStationId = result.StationId;
        return result;
    }

    public Task<LogbookChangeResponse> UpdateLogbookRecordAsync(string id, UpdateLogbookRecordRequest request, string? stationId = null,
        CancellationToken cancellationToken = default) => SendLogbookAsync<LogbookChangeResponse>(
        HttpMethod.Put, "/entries/" + Uri.EscapeDataString(id), request, stationId, cancellationToken);

    public Task<LogbookChangeResponse> DeleteLogbookRecordAsync(string id, string? stationId = null, CancellationToken cancellationToken = default) =>
        SendLogbookAsync<LogbookChangeResponse>(HttpMethod.Delete, "/entries/" + Uri.EscapeDataString(id), null, stationId, cancellationToken);

    public Task<LogbookChangeResponse> ImportLogbookAsync(string content, string? stationId = null, CancellationToken cancellationToken = default) =>
        SendLogbookAsync<LogbookChangeResponse>(HttpMethod.Post, "/import", new ImportLogbookRequest(content), stationId, cancellationToken);

    public Task<LogbookExport> ExportLogbookAsync(string search = "", string? stationId = null, CancellationToken cancellationToken = default) =>
        SendLogbookAsync<LogbookExport>(HttpMethod.Get, "/export?search=" + Uri.EscapeDataString(search), null, stationId, cancellationToken);

    public async Task<IReadOnlyList<LogbookBackup>> GetLogbookBackupsAsync(string? stationId = null, CancellationToken cancellationToken = default) =>
        await SendLogbookAsync<LogbookBackup[]>(HttpMethod.Get, "/backups", null, stationId, cancellationToken).ConfigureAwait(false);

    public Task<LogbookBackup> CreateLogbookBackupAsync(string? stationId = null, CancellationToken cancellationToken = default) =>
        SendLogbookAsync<LogbookBackup>(HttpMethod.Post, "/backups", null, stationId, cancellationToken);

    public Task<LogbookChangeResponse> RestoreLogbookBackupAsync(string id, string? stationId = null, CancellationToken cancellationToken = default) =>
        SendLogbookAsync<LogbookChangeResponse>(HttpMethod.Post, "/backups/" + Uri.EscapeDataString(id) + "/restore", null, stationId, cancellationToken);

    private async Task<T> SendLogbookAsync<T>(HttpMethod method, string suffix, object? body, string? stationId, CancellationToken cancellationToken)
    {
        if (stationId is null && _logbookStationId is null) await SearchLogbookAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        using HttpRequestMessage message = new(method, LogbookManagementPath + suffix);
        message.Headers.Add(LogbookProtocol.StationHeaderName, stationId ?? _logbookStationId);
        if (body is not null) message.Content = JsonContent.Create(body, options: JsonOptions);
        using HttpResponseMessage response = await _httpClient.SendAsync(message, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadRequiredAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }
}

