using System.Globalization;
using CWCopilot.Contracts;
using CWCopilot.Storage.Adif;

namespace CWCopilot.Agent;

public static class AgentLogbookManagementEndpoints
{
    public static IEndpointRouteBuilder MapLogbookManagementEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/v1/logbook/manage");
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                object? result = await next(context).ConfigureAwait(false);
                if (result is IValueHttpResult { Value: LogbookChangeResponse { Changed: > 0 } })
                {
                    AgentEventHub events = context.HttpContext.RequestServices.GetRequiredService<AgentEventHub>();
                    AgentRuntimeState state = context.HttpContext.RequestServices.GetRequiredService<AgentRuntimeState>();
                    OperatorLeaseManager leases = context.HttpContext.RequestServices.GetRequiredService<OperatorLeaseManager>();
                    AgentStatusResponse status = state.NotifyExternalChange(leases.GetSummary());
                    events.Publish(AgentEventType.StatusChanged, "Журнал станции обновлён.", status.Revision, code: "logbook.changed");
                }
                return result;
            }
            catch (AdifLogbookConflictException exception) { return Results.Conflict(new { Error = exception.Message }); }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
            { return Results.BadRequest(new { Error = exception.Message }); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { return Results.Problem("Не удалось сохранить или прочитать журнал. Проверьте свободное место и доступ к папке данных станции."); }
        });
        group.MapGet("/entries", async (string? search, int? page, int? pageSize, HttpContext context,
            AgentStationLogbookStore store, CancellationToken cancellationToken) =>
        {
            AdifLogbookManager manager = await store.OpenManagementAsync(cancellationToken).ConfigureAwait(false);
            AdifDocument document = await manager.ReadAsync(cancellationToken).ConfigureAwait(false);
            AdifDocumentRecord[] matching = Search(document, search);
            int size = Math.Clamp(pageSize ?? 100, 10, 250);
            int currentPage = Math.Clamp(page ?? 1, 1, Math.Max(1, (matching.Length + size - 1) / size));
            bool canEdit = !context.Items.TryGetValue(AgentAccessContext.RoleItemKey, out object? value) ||
                value is AgentAccessRole role && role >= AgentAccessRole.Operator;
            return Results.Ok(new LogbookPage(document.Records.Count, matching.Length, currentPage, size, canEdit,
                matching.Skip((currentPage - 1) * size).Take(size).Select(ToRecord).ToArray(), manager.ScopeId));
        });
        group.MapGet("/export", async (string? search, HttpRequest httpRequest, AgentStationLogbookStore store,
            CancellationToken cancellationToken) =>
        {
            AdifLogbookManager manager = await store.OpenManagementAsync(cancellationToken).ConfigureAwait(false);
            RequireScope(httpRequest, manager);
            AdifDocument result = new();
            AdifDocument source = await manager.ReadAsync(cancellationToken).ConfigureAwait(false);
            foreach ((string name, string value) in source.HeaderFields) result.HeaderFields[name] = value;
            result.Records.AddRange(Search(source, search));
            return Results.Ok(new LogbookExport(result.Format(DateTimeOffset.UtcNow), result.Records.Count));
        });
        group.MapPut("/entries/{id}", async (string id, HttpRequest httpRequest, UpdateLogbookRecordRequest request,
            AgentStationLogbookStore store, CancellationToken cancellationToken) =>
        {
            if (request.Comment?.Length > 4096) throw new ArgumentException("Комментарий не должен превышать 4096 символов.");
            Dictionary<string, string> fields = new(StringComparer.Ordinal)
            {
                ["QSO_DATE"] = request.StartedAtUtc.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                ["TIME_ON"] = request.StartedAtUtc.UtcDateTime.ToString("HHmmss", CultureInfo.InvariantCulture),
                ["CALL"] = (request.Callsign ?? string.Empty).Trim().ToUpperInvariant(),
                ["FREQ"] = request.FrequencyMegahertz?.ToString("G29", CultureInfo.InvariantCulture) ?? string.Empty,
                ["MODE"] = (request.Mode ?? string.Empty).Trim().ToUpperInvariant(),
                ["RST_SENT"] = (request.RstSent ?? string.Empty).Trim().ToUpperInvariant(),
                ["RST_RCVD"] = (request.RstReceived ?? string.Empty).Trim().ToUpperInvariant(),
                ["COMMENT"] = request.Comment ?? string.Empty
            };
            AdifLogbookManager manager = await store.OpenManagementAsync(cancellationToken).ConfigureAwait(false);
            RequireScope(httpRequest, manager);
            return Results.Ok(ToResponse(await manager.UpdateAsync(id, fields, cancellationToken).ConfigureAwait(false)));
        });
        group.MapDelete("/entries/{id}", async (string id, HttpRequest httpRequest, AgentStationLogbookStore store,
            CancellationToken cancellationToken) =>
        {
            AdifLogbookManager manager = await store.OpenManagementAsync(cancellationToken).ConfigureAwait(false);
            RequireScope(httpRequest, manager);
            return Results.Ok(ToResponse(await manager.DeleteAsync(id, cancellationToken).ConfigureAwait(false)));
        });
        group.MapPost("/import", async (ImportLogbookRequest request, HttpRequest httpRequest, AgentStationLogbookStore store,
            CancellationToken cancellationToken) =>
        {
            AdifLogbookManager manager = await store.OpenManagementAsync(cancellationToken).ConfigureAwait(false);
            RequireScope(httpRequest, manager);
            return Results.Ok(ToResponse(await manager.ImportAsync(request.Content, cancellationToken).ConfigureAwait(false)));
        });
        group.MapGet("/backups", async (HttpRequest httpRequest, AgentStationLogbookStore store, CancellationToken cancellationToken) =>
        {
            AdifLogbookManager manager = await store.OpenManagementAsync(cancellationToken).ConfigureAwait(false);
            RequireScope(httpRequest, manager);
            return Results.Ok(manager.ListBackups().Select(ToBackup));
        });
        group.MapPost("/backups", async (HttpRequest httpRequest, AgentStationLogbookStore store, CancellationToken cancellationToken) =>
        {
            AdifLogbookManager manager = await store.OpenManagementAsync(cancellationToken).ConfigureAwait(false);
            RequireScope(httpRequest, manager);
            return Results.Ok(ToBackup(await manager.BackupAsync(cancellationToken).ConfigureAwait(false)));
        });
        group.MapPost("/backups/{id}/restore", async (string id, HttpRequest httpRequest, AgentStationLogbookStore store,
            CancellationToken cancellationToken) =>
        {
            AdifLogbookManager manager = await store.OpenManagementAsync(cancellationToken).ConfigureAwait(false);
            RequireScope(httpRequest, manager);
            return Results.Ok(ToResponse(await manager.RestoreAsync(id, cancellationToken).ConfigureAwait(false)));
        });
        return endpoints;
    }

    private static AdifDocumentRecord[] Search(AdifDocument document, string? search)
    {
        if (search?.Length > 200) throw new ArgumentException("Поисковый запрос слишком длинный.");
        string[] terms = (search ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return document.Records.Where(record => terms.All(term =>
                (record.StartedAtUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " +
                    string.Join(' ', record.Fields.Values)).Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(static record => record.StartedAtUtc).ThenBy(static record => record.Id, StringComparer.Ordinal).ToArray();
    }

    private static void RequireScope(HttpRequest request, AdifLogbookManager manager)
    {
        if (!request.Headers[LogbookProtocol.StationHeaderName].ToString().Equals(manager.ScopeId, StringComparison.Ordinal))
            throw new AdifLogbookConflictException();
    }

    private static LogbookRecord ToRecord(AdifDocumentRecord record) => new(record.Id, record.StartedAtUtc,
        record.Callsign, record.FrequencyMegahertz, record.Get("MODE"), record.Get("RST_SENT"), record.Get("RST_RCVD"),
        record.Get("STATION_CALLSIGN"), record.Get("COMMENT"));
    private static LogbookChangeResponse ToResponse(AdifLogbookChange change) => new(change.Changed, change.Skipped, change.TotalCount, change.BackupId);
    private static LogbookBackup ToBackup(AdifLogbookBackup backup) => new(backup.Id, backup.CreatedAtUtc, backup.SizeBytes);
}
