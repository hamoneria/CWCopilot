using CWCopilot.Audio.Discovery;
using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Transmission;
using CWCopilot.Radio.Discovery;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CWCopilot.Agent.Training;

public static class TrainingServices
{
    public static void Register(IServiceCollection services, TrainingStationOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton<TrainingEther>();
        services.AddSingleton<TrainingScenarios>();
        services.AddSingleton<TrainingRoomProxy>();
        services.AddSingleton<TrainingRadio>();
        services.Replace(ServiceDescriptor.Singleton<IIcom7100SessionTransportFactory>(sp => sp.GetRequiredService<TrainingRadio>()));
        services.Replace(ServiceDescriptor.Singleton<IAgentAudioSamplerFactory>(sp => sp.GetRequiredService<TrainingRadio>()));
        services.Replace(ServiceDescriptor.Singleton<ICwAudioOutput>(sp => sp.GetRequiredService<TrainingRadio>()));
        services.Replace(ServiceDescriptor.Singleton<IAudioDeviceDiscovery>(sp => sp.GetRequiredService<TrainingRadio>()));
        services.Replace(ServiceDescriptor.Singleton<ISerialPortDiscovery>(sp => sp.GetRequiredService<TrainingRadio>()));
    }

    public static async Task InitializeAsync(WebApplication app, TrainingStationOptions options)
    {
        AgentStationProfileStore store = app.Services.GetRequiredService<AgentStationProfileStore>();
        ActiveAgentStationProfile active = await store.GetActiveAsync().ConfigureAwait(false);
        if (active.RadioModelId is not (AgentStationProfileStore.TrainingModelId or AgentStationProfileStore.XieguX6100ModelId))
            await store.UpdateIdentityAsync(active.Id, "Учебная станция", AgentStationProfileStore.TrainingModelId).ConfigureAwait(false);
        await store.UpdateHardwareAsync(h => h with
        {
            PortName = TrainingRadio.PortId,
            AudioInputId = TrainingRadio.AudioId,
            AudioInputDisplayName = "Учебный эфир · PCM",
            CwAudioOutputId = active.RadioModelId == AgentStationProfileStore.XieguX6100ModelId && h.CwAudioOutputId is null
                ? null : TrainingRadio.OutputId,
            CwAudioOutputDisplayName = active.RadioModelId == AgentStationProfileStore.XieguX6100ModelId && h.CwAudioOutputId is null
                ? null : "Учебный эфир · USB-CW",
            AudioInputIndex = null,
            AllowedTransmitBands = IaruRegion1CwBandCatalog.Bands.Select(b => b.Name).ToArray()
        }).ConfigureAwait(false);
        app.Use(async (context, next) =>
        {
            context.Response.Headers.Append("X-CWCopilot-Environment", "training");
            await next(context).ConfigureAwait(false);
        });
        app.MapGet("/training/v1/station", () => Results.Ok(new { options.StationId, Training = true }));
        app.MapGet("/training/v1/faults", (TrainingRadio radio) => Results.Ok(new TrainingHardwareFaults(
            radio.CatDisconnected, radio.AudioDisconnected, radio.CatResponseDelayMilliseconds,
            radio.StallCatDuringTransmitStatus, radio.StuckTransmit)));
        app.MapPut("/training/v1/faults", (TrainingFaults faults, TrainingRadio radio) =>
        {
            radio.CatDisconnected = faults.CatDisconnected;
            radio.AudioDisconnected = faults.AudioDisconnected;
            radio.CatResponseDelayMilliseconds = Math.Clamp(faults.CatResponseDelayMilliseconds, 0, 30_000);
            radio.StallCatDuringTransmitStatus = faults.StallCatDuringTransmitStatus;
            radio.StuckTransmit = faults.StuckTransmit;
            return Results.Ok();
        });
        if (!options.HostsRoom)
        {
            foreach ((string path, string[] methods) in new (string, string[])[]
            {
                ("/training/v1/room", ["GET"]),
                ("/training/v1/scenarios", ["GET", "POST", "DELETE"]),
                ("/training/v1/conditions", ["PUT"]),
                ("/training/v1/transmissions", ["POST"]),
                ("/training/v1/audio", ["POST"])
            })
                app.MapMethods(path, methods, (HttpContext context, TrainingRoomProxy proxy) => proxy.ForwardAsync(context, path));
            app.MapDelete("/training/v1/transmissions/{stationId}",
                (HttpContext context, string stationId, TrainingRoomProxy proxy) =>
                    proxy.ForwardAsync(context, "/training/v1/transmissions/" + Uri.EscapeDataString(stationId)));
            return;
        }
        app.MapGet("/training/v1/scenarios", () => Results.Ok(TrainingScenarios.Ids));
        app.MapPost("/training/v1/scenarios", (TrainingScenarioRequest request, TrainingScenarios scenarios) =>
        {
            try { return Results.Ok(scenarios.Start(request)); }
            catch (ArgumentException) { return Results.BadRequest(new { Error = "Некорректный учебный сценарий." }); }
            catch (InvalidOperationException) { return Results.Conflict(new { Error = "Учебный передатчик занят. Остановите упражнение и повторите запуск." }); }
        });
        app.MapDelete("/training/v1/scenarios", (TrainingScenarios scenarios) =>
        {
            scenarios.Stop();
            return Results.Ok();
        });
        app.MapGet("/training/v1/room", (TrainingEther ether) => Results.Ok(ether.Status));
        app.MapPut("/training/v1/conditions", (TrainingConditions conditions, TrainingEther ether) =>
        {
            try { ether.Configure(conditions); return Results.Ok(ether.Status); }
            catch (ArgumentException) { return Results.BadRequest(new { Error = "Некорректные условия учебного эфира." }); }
        });
        app.MapPost("/training/v1/transmissions", (TrainingTransmission transmission, TrainingEther ether) =>
        {
            try { return Results.Ok(ether.Transmit(transmission)); }
            catch (ArgumentException) { return Results.BadRequest(new { Error = "Некорректная учебная передача." }); }
            catch (InvalidOperationException) { return Results.Conflict(new { Error = "Учебный передатчик занят." }); }
        });
        app.MapDelete("/training/v1/transmissions/{stationId}", (string stationId, TrainingEther ether) =>
        {
            ether.Stop(stationId);
            return Results.Ok();
        });
        app.MapPost("/training/v1/audio", (TrainingAudioRequest request, TrainingEther ether) =>
        {
            try { return Results.Ok(ether.Receive(request)); }
            catch (ArgumentException) { return Results.BadRequest(new { Error = "Некорректный запрос учебного аудио." }); }
        });
    }
}

public sealed record TrainingFaults(
    bool CatDisconnected,
    bool AudioDisconnected,
    int CatResponseDelayMilliseconds = 0,
    bool StallCatDuringTransmitStatus = false,
    bool StuckTransmit = false);
