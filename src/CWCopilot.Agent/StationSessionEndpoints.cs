using CWCopilot.AI;
using CWCopilot.Contracts;

namespace CWCopilot.Agent;

public static class StationSessionEndpoints
{
    public static IEndpointRouteBuilder MapStationSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/v1/session");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context).ConfigureAwait(false); }
            catch (StationSessionConflictException)
            { return Results.Conflict(new { Code = "session_revision_conflict", Error = "Состояние станции изменилось. Обновите его." }); }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
            catch (StationSessionActionException exception)
            { return Results.BadRequest(new { exception.Code, Error = exception.Message }); }
            catch (AiProviderException exception)
            { return Results.BadRequest(new { exception.Code, Error = "Проверьте настройки AI на сервере станции." }); }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or InvalidDataException)
            { return Results.BadRequest(new { Code = "session_action_rejected", Error = exception.Message }); }
            catch (IOException)
            { return Results.Problem("Сессия станции недоступна. Проверьте доступ к диску на сервере.", statusCode: 503); }
        });
        group.MapGet("", (StationSessionService service, CancellationToken token) => service.GetSnapshotAsync(token));
        group.MapPut("", (HttpRequest http, UpdateStationSessionRequest request, StationSessionService service, CancellationToken token) =>
            service.UpdateAsync(http.Headers[AgentProtocol.LeaseHeaderName].ToString(), request, token));
        group.MapPost("/start", (HttpRequest http, StartStationSessionRequest request, StationSessionService service, CancellationToken token) =>
            service.StartAsync(http.Headers[AgentProtocol.LeaseHeaderName].ToString(), request, token));
        group.MapPost("/pause", (PauseStationSessionRequest request, StationSessionService service, CancellationToken token) =>
            service.PauseAsync(request, token));
        group.MapPost("/recover", (HttpRequest http, RecoverStationSessionRequest request, StationSessionService service, CancellationToken token) =>
            service.RecoverAsync(http.Headers[AgentProtocol.LeaseHeaderName].ToString(), request, token));
        return endpoints;
    }
}
