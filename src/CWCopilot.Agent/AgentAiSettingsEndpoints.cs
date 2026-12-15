using CWCopilot.AI;
using CWCopilot.Contracts;

namespace CWCopilot.Agent;

public static class AgentAiSettingsEndpoints
{
    public static IEndpointRouteBuilder MapAiSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/v1/settings/ai");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context).ConfigureAwait(false); }
            catch (StationSessionConflictException)
            { return Results.Conflict(new { Code = "ai_settings_conflict", Error = "Настройки AI изменились. Откройте их заново перед сохранением." }); }
            catch (AiProviderException exception)
            { return Results.BadRequest(new { exception.Code, Error = "Проверьте провайдера, модель, адрес API и ключ на сервере станции." }); }
            catch (Exception exception) when (exception is ArgumentException or InvalidDataException or System.Text.Json.JsonException)
            { return Results.BadRequest(new { Code = "ai_settings_invalid", Error = "Не удалось прочитать настройки AI. Проверьте значения и доступ к файлу на сервере станции." }); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { return Results.Problem("Настройки AI не сохранены. Проверьте доступ к диску и хранилищу ключей на сервере станции.", statusCode: 503); }
            catch (OperationCanceledException) when (!context.HttpContext.RequestAborted.IsCancellationRequested)
            { return Results.Problem("Сервер AI не ответил вовремя. Настройки не изменены.", statusCode: 504); }
        });
        group.MapGet("", (AgentAiSettingsService service, CancellationToken token) => service.ReadAsync(token));
        group.MapPut("", (UpdateAgentAiSettingsRequest request, AgentAiSettingsService service, CancellationToken token) =>
            service.SaveAsync(request, token));
        group.MapPost("/test", (TestAgentAiSettingsRequest request, AgentAiSettingsService service, CancellationToken token) =>
            service.TestAsync(request, token));
        return endpoints;
    }
}
