using System.Text.Json;
using System.Text.Json.Serialization;

using CWCopilot.Audio.Discovery;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;


namespace CWCopilot.Agent;

public static class AgentHostApplication
{
    public static async Task<WebApplication> CreateAsync(string[] args, CWCopilotDataPaths? paths = null, AgentOptions? optionsOverride = null,
        Training.TrainingStationOptions? training = null, TimeProvider? timeProvider = null)
    {
        AgentProcessStartup.WaitForPreviousInstance(args);
        CWCopilotDataPaths dataPaths = paths ?? CWCopilotDataPaths.Resolve(AppContext.BaseDirectory);
        if (paths is null && dataPaths.IsPortable)
        {
            PortableLocalDataMigrator.TryMigrate(AppContext.BaseDirectory);
        }
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Configuration
            .AddJsonFile(
                Path.Combine(dataPaths.MachineSettingsDirectory, "agent.json"),
                optional: true,
                reloadOnChange: false)
            .AddEnvironmentVariables()
            .AddCommandLine(args);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Routing.EndpointMiddleware", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Http.Result", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
        try
        {
            string diagnosticsDirectory = dataPaths.MachineDiagnosticsDirectory;
            string timestamp = DateTime.UtcNow.ToString(
                "yyyyMMddTHHmmssZ",
                System.Globalization.CultureInfo.InvariantCulture);
            AgentFileLoggerProvider fileLogger = new(
                    Path.Combine(
                        diagnosticsDirectory,
                        $"cwcopilot-agent-{timestamp}-{Environment.ProcessId}.log"));
            builder.Services.AddSingleton<ILoggerProvider>(_ => fileLogger);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The Agent remains operational even when the private runtime log is unavailable.
        }
        AgentOptions agentOptions = optionsOverride ?? AgentOptions.FromConfiguration(
            builder.Configuration,
            AppContext.BaseDirectory);
        agentOptions = optionsOverride ?? agentOptions;
        builder.WebHost.UseUrls(agentOptions.AdditionalListenUri is { } additional
            ? [agentOptions.ListenUri.AbsoluteUri.TrimEnd('/'), additional.AbsoluteUri.TrimEnd('/')]
            : [agentOptions.ListenUri.AbsoluteUri.TrimEnd('/')]);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = training is null ? 64 * 1024 : 8 * 1024 * 1024;
        });
        builder.Services.AddSingleton(agentOptions);
        builder.Services.AddSingleton(dataPaths);
        builder.Services.AddSingleton(new AgentTxSafetyStore(dataPaths.MachineSettingsDirectory));
        builder.Services.AddSingleton(AgentIdentity.Load(dataPaths.MachineSettingsDirectory, training is not null));
        builder.Services.AddSingleton(timeProvider ?? TimeProvider.System);
        builder.Services.AddSingleton<AgentRuntimeState>();
        builder.Services.AddSingleton<OperatorLeaseManager>();
        builder.Services.AddSingleton<AgentTransmissionGuard>();
        builder.Services.AddSingleton<OperatorActivityStore>();
        builder.Services.AddSingleton<QsoRobotArmManager>();
        builder.Services.AddSingleton<AgentEventHub>();
        builder.Services.AddSingleton<AgentAudioBroadcastHub>();
        builder.Services.AddSingleton<AgentAutomationCancellation>();
        builder.Services.AddSingleton<AgentAiSettingsService>();
        builder.Services.AddSingleton<AgentEmergencyStopService>();
        builder.Services.AddSingleton(
            new AgentStationProfileStore(
                Path.Combine(dataPaths.MachineSettingsDirectory, "station-profiles.json"),
                Path.Combine(dataPaths.MachineSettingsDirectory, "ic7100.json"),
                Path.Combine(dataPaths.MachineSettingsDirectory, "operator.json")));
        builder.Services.AddSingleton(serviceProvider =>
            new AgentStationLogbookStore(
                serviceProvider.GetRequiredService<AgentStationProfileStore>(),
                dataPaths.MachineLogbookDirectory,
                serviceProvider.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<AgentWorkedBeforeService>();
        builder.Services.AddSingleton(new StationSessionStore(dataPaths.MachineSettingsDirectory));
        builder.Services.AddSingleton<StationSessionService>();
        builder.Services.AddHostedService(static provider => provider.GetRequiredService<StationSessionService>());
        builder.Services.AddSingleton(
            new AgentDiagnosticsCatalog(
                dataPaths.MachineDiagnosticsDirectory));
        builder.Services.AddSingleton<IIcom7100SessionTransportFactory, Icom7100SessionTransportFactory>();
        builder.Services.AddSingleton<Icom7100AgentRadioSession>();
        builder.Services.AddSingleton<CWCopilot.Domain.Transmission.ICwAudioOutput, CWCopilot.Audio.Diagnostics.WasapiCwAudioOutput>();
        builder.Services.AddSingleton<CWCopilot.Radio.Discovery.ISerialPortDiscovery,
            CWCopilot.Radio.Discovery.SerialPortDiscovery>();
        builder.Services.AddSingleton<IAudioDeviceDiscovery, WasapiAudioDeviceDiscovery>();
        builder.Services.AddSingleton<IAgentAudioSamplerFactory, WasapiAgentAudioSamplerFactory>();
        builder.Services.AddSingleton<AgentAudioMonitorSession>();
        builder.Services.AddHostedService<RadioPollingService>();
        if (training is null && agentOptions.AutomaticReceive) builder.Services.AddHostedService<PassiveReceiveService>();
        builder.Services.AddHostedService<AgentTransmitWatchdog>();
        builder.Services.AddHostedService<HardwareShutdownService>();
        builder.Services.AddHostedService<AgentTrayService>();
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddSingleton(serviceProvider =>
        {
            JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
            options.Converters.Add(new JsonStringEnumConverter());
            return options;
        });

        if (training is not null) Training.TrainingServices.Register(builder.Services, training);
        WebApplication app = builder.Build();
        if (training is not null) await Training.TrainingServices.InitializeAsync(app, training).ConfigureAwait(false);
        app.Use(async (context, next) =>
        {
            bool browserAuthenticated = OperatorWebEndpoints.HasExplicitCredential(context.Request, agentOptions);
            if (!OperatorWebEndpoints.IsBrowserOriginAllowed(context.Request, browserAuthenticated) ||
                !OperatorWebEndpoints.IsBrowserHostAllowed(context, agentOptions, browserAuthenticated))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { Code = "browser_origin_rejected", Error = "Используйте адрес станции или разрешённое имя панели." }).ConfigureAwait(false);
                return;
            }
            await next(context).ConfigureAwait(false);
        });
        if (agentOptions.RemoteAccessEnabled && !agentOptions.TrustedNetworkMode)
        {
            app.Use(async (context, next) =>
            {
                if (OperatorWebEndpoints.IsPublicAsset(context.Request))
                {
                    await next(context).ConfigureAwait(false);
                    return;
                }
                string supplied = context.Request.Headers[AgentProtocol.AccessTokenHeaderName].ToString();
                AgentAccessRole? grantedRole = AgentAccessAuthenticator.Authenticate(agentOptions, supplied, context.Connection.LocalIpAddress);
                if (grantedRole is null)
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(new { Error = "Agent authentication failed." })
                        .ConfigureAwait(false);
                    return;
                }

                AgentAccessRole requiredRole = AgentAccessPolicy.GetRequiredRole(
                    context.Request.Method,
                    context.Request.Path.Value ?? "/");
                if (!(grantedRole == AgentAccessRole.Monitor && HttpMethods.IsGet(context.Request.Method)) &&
                    !AgentAccessPolicy.Allows(grantedRole.Value, requiredRole))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(
                            new { Error = "Agent credential does not allow this operation." })
                        .ConfigureAwait(false);
                    return;
                }

                context.Items[AgentAccessContext.RoleItemKey] = grantedRole.Value;

                await next(context).ConfigureAwait(false);
            });
        }
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.Equals("/api/v1/logbook/manage/import", StringComparison.OrdinalIgnoreCase) &&
                context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
                // JSON может кодировать один символ ADIF шестью байтами. Сам документ ограничен 20 MiB в хранилище.
                bodyLimit.MaxRequestBodySize = 128 * 1024 * 1024;
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.Append("Referrer-Policy", "no-referrer");
            context.Response.Headers.Append("X-Frame-Options", "DENY");
            await next(context).ConfigureAwait(false);
        });
        app.MapAgentEndpoints();
        app.MapOperatorWeb();
        app.MapLogbookManagementEndpoints();
        app.MapStationSessionEndpoints();
        app.MapAiSettingsEndpoints();
        app.MapGet("/api/v1/operator/activity", (OperatorActivityStore activity) => activity.Read() is { } current
            ? Results.Json(current) : Results.Text("null", "application/json"));
        app.MapPut("/api/v1/operator/activity", (HttpRequest request, OperatorActivity activity, OperatorActivityStore store) =>
        {
            try
            {
                store.Write(request.Headers[AgentProtocol.LeaseHeaderName].ToString(), activity);
                return Results.Ok();
            }
            catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
            catch (ArgumentException) { return Results.BadRequest(); }
        });

        AgentRuntimeState runtimeState = app.Services.GetRequiredService<AgentRuntimeState>();
        AgentEventHub eventHub = app.Services.GetRequiredService<AgentEventHub>();
        AgentStatusResponse initialStatus;
        try
        {
            ActiveAgentStationProfile initialStation = await app.Services
                .GetRequiredService<AgentStationProfileStore>().GetActiveAsync().ConfigureAwait(false);
            initialStatus = runtimeState.ResetForStationProfile(
                initialStation.RadioModelName, lease: null, initialStation.Hardware);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or ArgumentException)
        {
            const string error = "Saved station settings could not be loaded.";
            runtimeState.UpdateRadio(new(null, AgentDeviceConnectionState.Faulted, null, null, false, true, error), null);
            initialStatus = runtimeState.UpdateAudio(new(AgentDeviceConnectionState.Faulted, null, false, error), null);
        }
        if (app.Services.GetRequiredService<AgentTxSafetyStore>().RequiresRecovery)
            initialStatus = runtimeState.RequestStop(lease: null, safeStateConfirmed: false);
        eventHub.Publish(
            AgentEventType.AgentStarted,
            agentOptions.RemoteAccessEnabled
                ? agentOptions.TrustedNetworkMode
                    ? "CWCopilot Agent started in trusted LAN/VPN mode."
                    : "CWCopilot Agent started in authenticated VPN mode."
                : "CWCopilot Agent started in loopback-only mode.",
            initialStatus.Revision);


        return app;
    }
}
