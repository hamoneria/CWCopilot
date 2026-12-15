namespace CWCopilot.SimulatorHost;

public static class VirtualEtherEndpoints
{
    public static IEndpointRouteBuilder MapVirtualEtherEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder ether = endpoints.MapGroup("/ether/v1");
        ether.MapGet("/health", (VirtualEtherState state) => state.GetStatus());
        ether.MapGet("/status", (VirtualEtherState state) => state.GetStatus());
        ether.MapPut(
            "/stations/{stationId}",
            (string stationId, VirtualStationRegistration request, VirtualEtherState state) =>
                state.Register(request with { StationId = stationId }));
        ether.MapGet(
            "/stations/{stationId}/deliveries",
            (string stationId, long? after, VirtualEtherState state) =>
                state.GetDeliveries(stationId, after ?? 0));
        ether.MapPost(
            "/transmissions",
            (VirtualTransmissionStartRequest request, VirtualEtherState state) =>
                state.StartTransmission(request));
        ether.MapPost(
            "/transmissions/{transmissionId}/finish",
            (string transmissionId, VirtualTransmissionFinishRequest request,
                VirtualEtherState state) =>
            {
                state.FinishTransmission(transmissionId, request);
                return Results.NoContent();
            });
        ether.MapPost(
            "/stations/{stationId}/stop",
            (string stationId, VirtualEtherState state) =>
            {
                state.StopStation(stationId);
                return Results.NoContent();
            });
        return endpoints;
    }
}
