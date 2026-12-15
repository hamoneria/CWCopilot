using System.Globalization;
using System.Text.Json;
using CWCopilot.Contracts;

namespace CWCopilot.SimulatorHost;

public static class SimulatorEndpoints
{
    public static IEndpointRouteBuilder MapSimulatorEndpoints(
        this IEndpointRouteBuilder endpoints,
        bool includeLegacySimulationControl = true)
    {
        RouteGroupBuilder api = endpoints.MapGroup("/api/v1");
        api.MapGet("/health", GetHealth);
        api.MapGet("/status", (SimulatorState state) => state.GetStatus());
        api.MapGet("/events", StreamEventsAsync);
        api.MapGet("/settings", (SimulatorState state) => state.GetSettings());
        api.MapGet("/settings/stations", (SimulatorState state) => state.GetStations());
        api.MapPut(
            "/settings/stations",
            (HttpContext context, ApplyAgentStationProfilesRequest request, SimulatorState state) =>
                state.ApplyStations(Lease(context), request));
        api.MapPost(
            "/settings/stations",
            (HttpContext context, CreateAgentStationProfileRequest request, SimulatorState state) =>
                state.CreateStation(Lease(context), request));
        api.MapPut(
            "/settings/stations/{profileId}",
            (HttpContext context, string profileId, UpdateAgentStationProfileRequest request,
                SimulatorState state) =>
                state.UpdateStation(Lease(context), profileId, request));
        api.MapDelete(
            "/settings/stations/{profileId}",
            (HttpContext context, string profileId, SimulatorState state) =>
                state.DeleteStation(Lease(context), profileId));
        api.MapPost(
            "/settings/stations/{profileId}/activate",
            (HttpContext context, string profileId, SimulatorState state) =>
                state.ActivateStation(Lease(context), profileId));
        api.MapGet(
            "/settings/hardware/discovery",
            (SimulatorState state) => state.GetHardwareDiscovery());
        api.MapPut(
            "/settings/operator",
            (HttpContext context, UpdateOperatorProfileRequest request, SimulatorState state) =>
                state.UpdateOperator(Lease(context), request));
        api.MapPut(
            "/settings/hardware/transmit-bands",
            (HttpContext context, UpdateTransmitBandsRequest request, SimulatorState state) =>
                state.UpdateTransmitBands(Lease(context), request));
        api.MapPut(
            "/settings/hardware",
            (HttpContext context, UpdateHardwareProfileRequest request, SimulatorState state) =>
                state.UpdateHardware(Lease(context), request));
        api.MapGet(
            "/logbook",
            (HttpContext context, SimulatorState state) =>
                state.GetLogbook(ParseLimit(context, 100, 500)));
        api.MapPost(
            "/logbook",
            (HttpContext context, AppendQsoLogRequest request, SimulatorState state) =>
                state.AppendQso(Lease(context), request));
        api.MapPost(
            "/logbook/worked-before",
            (HttpContext context, CheckWorkedBeforeRequest request, SimulatorState state) =>
                state.CheckWorkedBefore(Lease(context), request));
        api.MapGet(
            "/diagnostics",
            () => new AgentDiagnosticsResponse([]));

        api.MapPost(
            "/operator/lease",
            (AcquireOperatorLeaseRequest request, SimulatorState state) =>
                state.AcquireLease(request));
        api.MapPost(
            "/operator/lease/renew",
            (HttpContext context, RenewOperatorLeaseRequest request, SimulatorState state) =>
                state.RenewLease(Lease(context), request));
        api.MapDelete(
            "/operator/lease",
            (HttpContext context, SimulatorState state) =>
            {
                state.ReleaseLease(Lease(context));
                return Results.NoContent();
            });
        api.MapGet(
            "/operator/handoff",
            (SimulatorState state) =>
                state.GetHandoff() is { } handoff
                    ? Results.Ok(handoff)
                    : Results.NoContent());
        api.MapPost(
            "/operator/handoff",
            (RequestOperatorHandoffRequest request, SimulatorState state) =>
                state.RequestHandoff(request));
        api.MapPost(
            "/operator/handoff/approve",
            (HttpContext context, ResolveOperatorHandoffRequest request, SimulatorState state) =>
                state.ResolveHandoff(Lease(context), request, approve: true));
        api.MapPost(
            "/operator/handoff/deny",
            (HttpContext context, ResolveOperatorHandoffRequest request, SimulatorState state) =>
                state.ResolveHandoff(Lease(context), request, approve: false));
        api.MapPost(
            "/operator/handoff/claim",
            (HttpContext context, SimulatorState state) =>
                state.ClaimHandoff(
                    Header(context, AgentProtocol.HandoffClaimHeaderName)));

        api.MapPost(
            "/radio/connect",
            (HttpContext context, SimulatorState state) =>
                state.ConnectRadio(Lease(context)));
        api.MapPost(
            "/radio/refresh",
            (HttpContext context, SimulatorState state) =>
                state.RefreshRadio(Lease(context)));
        api.MapPost(
            "/radio/disconnect",
            (HttpContext context, SimulatorState state) =>
                state.DisconnectRadio(Lease(context)));
        api.MapPost(
            "/radio/receive/configure",
            (HttpContext context, ConfigureReceiveRequest request, SimulatorState state) =>
                state.ConfigureReceive(Lease(context), request));
        api.MapPost(
            "/radio/receive/start",
            (ConfigureReceiveRequest request, SimulatorState state) =>
                state.StartReceiveWithoutLease(request));
        api.MapPost(
            "/audio/monitor/start",
            (HttpContext context, SimulatorState state) =>
                state.StartAudio(Lease(context)));
        api.MapPost(
            "/audio/monitor/stop",
            (HttpContext context, SimulatorState state) =>
                state.StopAudio(Lease(context)));
        api.MapPost(
            "/radio/cw/send",
            (HttpContext context, SendCwRequest request, SimulatorState state) =>
                state.SendManualCwAsync(
                    Lease(context),
                    request,
                    context.RequestAborted));
        api.MapGet(
            "/robot/arm",
            (SimulatorState state) => state.GetArmStatus());
        api.MapPost(
            "/robot/arm",
            (HttpContext context, QsoRobotArmRequest request, SimulatorState state) =>
                state.ArmRobot(Lease(context), request));
        api.MapDelete(
            "/robot/arm",
            (HttpContext context, SimulatorState state) =>
                state.DisarmRobot(Lease(context)));
        api.MapPost(
            "/robot/cw/send",
            (HttpContext context, SendCwRequest request, SimulatorState state) =>
                state.SendRobotCwAsync(
                    Lease(context),
                    request,
                    context.RequestAborted));
        api.MapPost(
            "/control/stop",
            (SimulatorState state) => state.Stop());

        if (!includeLegacySimulationControl)
        {
            return endpoints;
        }

        RouteGroupBuilder simulation = endpoints.MapGroup("/simulation");
        simulation.MapGet(
            "/state",
            (SimulatorState state) => state.GetSimulationState());
        simulation.MapPost(
            "/rx",
            (SimulationCwRequest request, SimulatorState state, HttpContext context) =>
                state.InjectDecodedCwAsync(
                    request.Text,
                    request.WordsPerMinute,
                    request.ToneFrequencyHz,
                    context.RequestAborted));
        simulation.MapPost(
            "/cw",
            (SimulationCwRequest request, SimulatorState state, HttpContext context) =>
                state.InjectDecodedCwAsync(
                    request.Text,
                    request.WordsPerMinute,
                    request.ToneFrequencyHz,
                    context.RequestAborted));
        simulation.MapPut(
            "/timing",
            (SimulationTimingRequest request, SimulatorState state) =>
                state.SetTimeScale(request));
        simulation.MapPost(
            "/scenario/start",
            (SimulationScenarioRequest request, SimulatorState state, HttpContext context) =>
                state.StartScenarioAsync(request, context.RequestAborted));
        simulation.MapPost(
            "/scenario/pause",
            (SimulatorState state) => state.PauseScenarioAsync());
        simulation.MapPost(
            "/scenario/resume",
            (SimulatorState state) => state.ResumeScenario());
        simulation.MapPost(
            "/scenario/step",
            (SimulatorState state, HttpContext context) =>
                state.AdvanceScenarioAsync(context.RequestAborted));
        simulation.MapPost(
            "/scenario/stop",
            (SimulatorState state) => state.StopScenarioAsync());
        simulation.MapPost(
            "/reset",
            (SimulatorState state) => state.ResetSimulationAsync());
        return endpoints;
    }

    private static IResult GetHealth(
        SimulatorState state,
        TimeProvider timeProvider)
    {
        return Results.Ok(new AgentHealthResponse(
            AgentProtocol.Version,
            "simulation-1.0",
            "SIMULATION",
            state.StartedAtUtc,
            timeProvider.GetUtcNow(),
            "Robot",
            [AgentCapability.Simulation]));
    }

    private static async Task StreamEventsAsync(
        HttpContext context,
        SimulatorEventHub eventHub,
        JsonSerializerOptions jsonOptions)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache, no-store";
        context.Response.Headers.Append("X-Accel-Buffering", "no");
        await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);

        await foreach (AgentEvent agentEvent in eventHub
            .Subscribe(context.RequestAborted)
            .ConfigureAwait(false))
        {
            string json = JsonSerializer.Serialize(agentEvent, jsonOptions);
            await context.Response.WriteAsync(
                    $"id: {agentEvent.Sequence}\n" +
                    $"event: {agentEvent.Type}\n" +
                    $"data: {json}\n\n",
                    context.RequestAborted)
                .ConfigureAwait(false);
            await context.Response.Body.FlushAsync(context.RequestAborted)
                .ConfigureAwait(false);
        }
    }

    private static string Lease(HttpContext context) =>
        Header(context, AgentProtocol.LeaseHeaderName);

    private static string Header(HttpContext context, string name) =>
        context.Request.Headers[name].FirstOrDefault() ?? string.Empty;

    private static int ParseLimit(HttpContext context, int defaultValue, int maximum)
    {
        string? raw = context.Request.Query["limit"].FirstOrDefault();
        return string.IsNullOrWhiteSpace(raw)
            ? defaultValue
            : int.TryParse(
                raw,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int value) && value is >= 1 && value <= maximum
                ? value
                : throw new SimulatorApiException(
                    StatusCodes.Status400BadRequest,
                    "invalid_limit",
                    $"Limit must be between 1 and {maximum}.");
    }
}
