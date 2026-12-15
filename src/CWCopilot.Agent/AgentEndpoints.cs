using System.Text.Json;
using CWCopilot.Audio.Discovery;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Discovery;
using CWCopilot.Storage.Adif;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Agent;

public static class AgentEndpoints
{
    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder api = endpoints.MapGroup("/api/v1");
        api.MapAudioStream();
        api.MapGet("/health", GetHealth);
        api.MapGet("/status", GetStatus);
        api.MapGet("/events", StreamEventsAsync);
        api.MapGet("/settings", GetSettingsAsync);
        api.MapGet("/settings/stations", GetStationProfilesAsync);
        api.MapPut("/settings/stations", ApplyStationProfilesAsync);
        api.MapPost("/settings/stations", CreateStationProfileAsync);
        api.MapPut("/settings/stations/{profileId}", UpdateStationProfileAsync);
        api.MapDelete("/settings/stations/{profileId}", DeleteStationProfileAsync);
        api.MapPost("/settings/stations/{profileId}/activate", ActivateStationProfileAsync);
        api.MapGet("/settings/hardware/discovery", GetHardwareDiscoveryAsync);
        api.MapPut("/settings/operator", UpdateOperatorProfileAsync);
        api.MapPut("/settings/hardware", UpdateHardwareProfileAsync);
        api.MapPut("/settings/hardware/transmit-bands", UpdateTransmitBandsAsync);
        api.MapGet("/logbook", GetLogbookAsync);
        api.MapPost("/logbook", AppendQsoLogAsync);
        api.MapPost("/logbook/worked-before", CheckWorkedBeforeAsync);
        api.MapGet("/diagnostics", GetDiagnostics);
        api.MapPost("/operator/lease", AcquireLease);
        api.MapPost("/operator/lease/renew", RenewLease);
        api.MapDelete("/operator/lease", ReleaseLease);
        api.MapGet("/operator/handoff", GetOperatorHandoff);
        api.MapPost("/operator/handoff", RequestOperatorHandoff);
        api.MapPost("/operator/handoff/approve", ApproveOperatorHandoffAsync);
        api.MapPost("/operator/handoff/deny", DenyOperatorHandoff);
        api.MapPost("/operator/handoff/claim", ClaimOperatorHandoff);
        api.MapPost("/control/stop", Stop);
        api.MapGet("/robot/arm", GetQsoRobotArmStatus);
        api.MapPost("/robot/arm", ArmQsoRobot);
        api.MapDelete("/robot/arm", DisarmQsoRobot);
        api.MapPost("/robot/cw/send", SendQsoRobotCwAsync);
        api.MapPost("/radio/connect", ConnectRadioAsync);
        api.MapPost("/radio/refresh", RefreshRadioAsync);
        api.MapPost("/radio/receive/configure", ConfigureReceiveAsync);
        api.MapPost("/radio/receive/start", StartReceiveWithoutLeaseAsync);
        api.MapPost("/radio/cw/send", SendCwAsync);
        api.MapPost("/radio/disconnect", DisconnectRadioAsync);
        api.MapPost("/audio/monitor/start", StartAudioMonitorAsync);
        api.MapPost("/audio/monitor/stop", StopAudioMonitorAsync);
        api.MapGet("/audio/decoder", (AgentAudioMonitorSession audio, CancellationToken token) =>
            audio.GetReceptionSettingsAsync(token));
        api.MapPut("/audio/decoder", async (HttpRequest request, AgentCwReceptionSettings settings,
            OperatorLeaseManager leases, AgentAudioMonitorSession audio, CancellationToken token) =>
        {
            if (!HasValidLease(request, leases)) return Results.Unauthorized();
            try { return Results.Ok(await audio.ConfigureReceptionAsync(settings, token).ConfigureAwait(false)); }
            catch (ArgumentException) { return Results.BadRequest(new { Error = "Выберите тон от 300 до 1200 Гц и от 1 до 4 сигналов." }); }
        });
        return endpoints;
    }

    private static IResult GetHealth(
        HttpContext httpContext,
        AgentRuntimeState state,
        TimeProvider timeProvider)
    {
        var build = CWCopilot.Storage.Updates.ProductBuild.Current;
        string serviceVersion = build.Version;
        return Results.Ok(
            new AgentHealthResponse(
                AgentProtocol.Version,
                serviceVersion,
                "Healthy",
                state.StartedAtUtc,
                timeProvider.GetUtcNow(),
                httpContext.Items.TryGetValue(
                    AgentAccessContext.RoleItemKey,
                    out object? roleValue) && roleValue is AgentAccessRole role
                    ? role.ToString()
                    : AgentAccessRole.Robot.ToString(),
                GetCapabilities(httpContext), build.Sha256));
    }

    private static List<string> GetCapabilities(HttpContext context)
    {
        List<string> capabilities = [];
        if (context.RequestServices.GetService<AgentIdentity>()?.IsTraining == true) capabilities.Add(AgentCapability.Simulation);
        if (context.RequestServices.GetService<StationSessionService>()?.IsReady == true) capabilities.Add(AgentCapability.StationSession);
        if (context.RequestServices.GetService<AgentAiSettingsService>() is not null)
        {
            capabilities.Add(AgentCapability.AiSettings);
            capabilities.Add(AgentCapability.AiConversationPolicy);
        }
        return capabilities;
    }

    private static IResult GetStatus(
        AgentRuntimeState state,
        OperatorLeaseManager leaseManager,
        QsoRobotArmManager armManager,
        StationSessionService sessions)
    {
        OperatorLeaseSummary? lease = leaseManager.GetSummary();
        QsoRobotArmStatus arm = armManager.GetStatus();
        AgentStatusResponse status = state.GetSnapshot(lease);
        if (!arm.IsArmed && status.RunMode == AgentRunMode.QsoRobot && !sessions.AutomationActive)
        {
            status = state.SetRunMode(AgentRunMode.Manual, lease);
        }

        return Results.Ok(status);
    }

    private static async Task<IResult> GetQsoRobotArmStatus(
        QsoRobotArmManager armManager,
        AgentStationProfileStore stationStore,
        CancellationToken cancellationToken)
    {
        ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);
        QsoRobotArmStatus status = armManager.GetStatus();
        return station.RequiresCwAudioOutput
            ? Results.Ok(status with
            {
                CapabilityEnabled = false,
                IsArmed = false,
                ExpiresAtUtc = null,
                FrequencyHz = null,
                RfPowerLevel = null,
                WordsPerMinute = null,
                RemainingMessages = 0
            })
            : Results.Ok(status);
    }

    private static async Task<IResult> ArmQsoRobot(
        HttpRequest httpRequest,
        QsoRobotArmRequest request,
        OperatorLeaseManager leaseManager,
        AgentStationProfileStore stationStore,
        QsoRobotArmManager armManager,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        string? token = GetLeaseToken(httpRequest);
        OperatorLeaseSummary? lease = leaseManager.GetSummary();
        if (token is null || lease is null || !leaseManager.IsOwner(token))
        {
            return Results.Unauthorized();
        }

        try
        {
            ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken)
                .ConfigureAwait(false);
            if (station.RequiresCwAudioOutput)
            {
                throw new InvalidOperationException(
                    "Выберите USB-аудиовыход трансивера X6100 для передачи CW.");
            }
            Icom7100Settings hardware = station.Hardware;
            QsoRobotArmStatus arm = armManager.Arm(
                request,
                token,
                lease,
                hardware.AllowedTransmitBands,
                hardware.MaximumRfPowerLevelsByBand);
            AgentStatusResponse status = state.SetRunMode(AgentRunMode.QsoRobot, lease);
            eventHub.Publish(
                AgentEventType.QsoRobotArmed,
                "QSO robot received bounded short-lived TX permission.",
                status.Revision);
            return Results.Ok(arm);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static IResult DisarmQsoRobot(
        HttpRequest httpRequest,
        OperatorLeaseManager leaseManager,
        QsoRobotArmManager armManager,
        AgentRuntimeState state,
        AgentEventHub eventHub)
    {
        string? token = GetLeaseToken(httpRequest);
        if (token is null || !leaseManager.IsOwner(token))
        {
            return Results.Unauthorized();
        }

        armManager.Disarm(token);
        AgentStatusResponse status = state.SetRunMode(
            AgentRunMode.Manual,
            leaseManager.GetSummary());
        eventHub.Publish(
            AgentEventType.QsoRobotDisarmed,
            "QSO robot TX permission was revoked.",
            status.Revision);
        return Results.Ok(armManager.GetStatus());
    }

    private static async Task<IResult> GetSettingsAsync(
        HttpContext context,
        AgentStationProfileStore stationStore,
        CancellationToken cancellationToken)
    {
        ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);
        OperatorProfile? operatorProfile = station.Operator;
        return Results.Ok(
            new AgentSettingsResponse(
                operatorProfile is null
                    ? null
                    : new AgentOperatorProfile(
                        operatorProfile.Callsign,
                        operatorProfile.Name,
                        operatorProfile.Qth,
                        operatorProfile.Locator,
                        operatorProfile.Country,
                        operatorProfile.City),
                CreateHardwareSettings(station.RadioModelName, station.Hardware),
                station.Id,
                station.Name,
                station.RadioModelId,
                context.RequestServices.GetService<AgentIdentity>()?.Id,
                context.RequestServices.GetService<AgentIdentity>()?.IsTraining ?? false));
    }

    private static async Task<IResult> GetStationProfilesAsync(
        AgentStationProfileStore stationStore,
        CancellationToken cancellationToken) =>
        Results.Ok(await stationStore.GetProfilesAsync(cancellationToken).ConfigureAwait(false));

    private static async Task<IResult> ApplyStationProfilesAsync(
        HttpRequest httpRequest,
        ApplyAgentStationProfilesRequest request,
        OperatorLeaseManager leaseManager,
        AgentStationProfileStore stationStore,
        AgentEmergencyStopService emergencyStopService,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        try
        {
            AgentStationProfilesResponse before = await stationStore.GetProfilesAsync(cancellationToken)
                .ConfigureAwait(false);
            AgentStationProfileSummary currentActive = before.Profiles.First(static profile =>
                profile.IsActive);
            AgentStationProfileDefinition requestedActive = request.Profiles.First(profile =>
                profile.Id.Equals(request.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
            string requestedModel = AgentStationProfileStore.NormalizeRadioModelId(
                requestedActive.RadioModelId);
            bool hardwareIdentityChanges =
                !currentActive.Id.Equals(request.ActiveProfileId, StringComparison.OrdinalIgnoreCase) ||
                !currentActive.RadioModelId.Equals(requestedModel, StringComparison.OrdinalIgnoreCase);
            if (hardwareIdentityChanges)
            {
                AgentEmergencyStopResult stop = await emergencyStopService.ExecuteAsync(
                        "station-profiles-apply")
                    .ConfigureAwait(false);
                if (!stop.SafeStateConfirmed)
                {
                    return Results.Json(
                        new { Error = "Profiles were not saved because safe STOP was not confirmed." },
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            }

            AgentStationProfilesResponse profiles = await stationStore.ApplyCatalogAsync(
                    request,
                    cancellationToken)
                .ConfigureAwait(false);
            AgentStatusResponse status = hardwareIdentityChanges
                ? state.ResetForStationProfile(
                    AgentStationProfileStore.GetRadioModelName(requestedModel),
                    leaseManager.GetSummary(),
                    (await stationStore.GetActiveAsync(cancellationToken).ConfigureAwait(false)).Hardware)
                : state.NotifyExternalChange(leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.StatusChanged,
                hardwareIdentityChanges
                    ? "Profiles saved; the active station was switched safely."
                    : "Station profiles saved.",
                status.Revision);
            return Results.Ok(profiles);
        }
        catch (Exception exception) when (exception is ArgumentException or
            InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> CreateStationProfileAsync(
        HttpRequest httpRequest,
        CreateAgentStationProfileRequest request,
        OperatorLeaseManager leaseManager,
        AgentStationProfileStore stationStore,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        try
        {
            AgentStationProfilesResponse profiles = await stationStore.CreateAsync(
                    request.Name,
                    request.RadioModelId,
                    cancellationToken)
                .ConfigureAwait(false);
            AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.StatusChanged,
                "A new local station profile was created.",
                status.Revision);
            return Results.Ok(profiles);
        }
        catch (Exception exception) when (exception is ArgumentException or
            InvalidDataException or InvalidOperationException)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> UpdateStationProfileAsync(
        string profileId,
        HttpRequest httpRequest,
        UpdateAgentStationProfileRequest request,
        OperatorLeaseManager leaseManager,
        AgentStationProfileStore stationStore,
        AgentEmergencyStopService emergencyStopService,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        try
        {
            AgentStationProfilesResponse before = await stationStore.GetProfilesAsync(cancellationToken)
                .ConfigureAwait(false);
            AgentStationProfileSummary current = before.Profiles.First(profile =>
                profile.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
            string normalizedModel = AgentStationProfileStore.NormalizeRadioModelId(
                request.RadioModelId);
            if (current.IsActive && !current.RadioModelId.Equals(
                    normalizedModel,
                    StringComparison.OrdinalIgnoreCase))
            {
                AgentEmergencyStopResult stop = await emergencyStopService.ExecuteAsync(
                        "station-profile-model")
                    .ConfigureAwait(false);
                if (!stop.SafeStateConfirmed)
                {
                    return Results.Json(
                        new { Error = "The model was not changed because safe STOP was not confirmed." },
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            }

            AgentStationProfilesResponse profiles = await stationStore.UpdateIdentityAsync(
                    profileId,
                    request.Name,
                    normalizedModel,
                    cancellationToken)
                .ConfigureAwait(false);
            if (current.IsActive && !current.RadioModelId.Equals(
                    normalizedModel,
                    StringComparison.OrdinalIgnoreCase))
            {
                state.ResetForStationProfile(
                    AgentStationProfileStore.GetRadioModelName(normalizedModel),
                    leaseManager.GetSummary(),
                    (await stationStore.GetActiveAsync(cancellationToken).ConfigureAwait(false)).Hardware);
            }
            AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.StatusChanged,
                "Station profile updated.",
                status.Revision);
            return Results.Ok(profiles);
        }
        catch (Exception exception) when (exception is ArgumentException or
            InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> DeleteStationProfileAsync(
        string profileId,
        HttpRequest httpRequest,
        OperatorLeaseManager leaseManager,
        AgentStationProfileStore stationStore,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        try
        {
            AgentStationProfilesResponse profiles = await stationStore.DeleteAsync(
                    profileId,
                    cancellationToken)
                .ConfigureAwait(false);
            AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.StatusChanged,
                "Inactive station profile deleted.",
                status.Revision);
            return Results.Ok(profiles);
        }
        catch (Exception exception) when (exception is ArgumentException or
            InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> ActivateStationProfileAsync(
        string profileId,
        HttpRequest httpRequest,
        OperatorLeaseManager leaseManager,
        AgentStationProfileStore stationStore,
        AgentEmergencyStopService emergencyStopService,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        try
        {
            AgentStationProfilesResponse before = await stationStore.GetProfilesAsync(cancellationToken)
                .ConfigureAwait(false);
            AgentStationProfileSummary requested = before.Profiles.First(profile =>
                profile.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
            if (requested.IsActive)
            {
                return Results.Ok(before);
            }

            AgentEmergencyStopResult stop = await emergencyStopService.ExecuteAsync(
                    "station-profile-switch")
                .ConfigureAwait(false);
            if (!stop.SafeStateConfirmed)
            {
                return Results.Json(
                    new { Error = "The station was not switched because safe STOP was not confirmed." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            AgentStationProfilesResponse profiles = await stationStore.ActivateAsync(
                    profileId,
                    cancellationToken)
                .ConfigureAwait(false);
            AgentStatusResponse status = state.ResetForStationProfile(
                requested.RadioModelName,
                leaseManager.GetSummary(),
                (await stationStore.GetActiveAsync(cancellationToken).ConfigureAwait(false)).Hardware);
            eventHub.Publish(
                AgentEventType.StatusChanged,
                "The active station was switched safely; radio and audio are awaiting start.",
                status.Revision);
            return Results.Ok(profiles);
        }
        catch (Exception exception) when (exception is ArgumentException or
            InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> GetHardwareDiscoveryAsync(
        ISerialPortDiscovery serialPortDiscovery,
        IAudioDeviceDiscovery audioDeviceDiscovery,
        AgentStationProfileStore stationStore,
        CancellationToken cancellationToken)
    {
        ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);
        Icom7100Settings saved = station.Hardware;
        string[] ports = serialPortDiscovery.Discover()
            .Select(static device => device.PortName)
            .ToArray();
        IReadOnlyList<AudioDeviceInfo> devices = audioDeviceDiscovery.DiscoverActiveDevices();
        AgentAudioInputOption[] inputs = devices
            .Where(static device => device.Flow == AudioDeviceFlow.Input)
            .Select(static device => new AgentAudioInputOption(
                device.Id,
                device.DisplayName,
                device.IsDefault))
            .ToArray();
        return Results.Ok(new AgentHardwareDiscoveryResponse(
            ports,
            inputs,
            saved.PortName,
            saved.BaudRate,
            saved.AudioInputId,
            station.RadioModelId == AgentStationProfileStore.XieguX6100ModelId
                ? devices.Where(static device => device.Flow == AudioDeviceFlow.Output)
                    .Select(static device => new AgentAudioInputOption(device.Id, device.DisplayName, device.IsDefault)).ToArray()
                : null,
            saved.CwAudioOutputId,
            saved.CwAudioOutputLevelPercent));
    }

    private static async Task<IResult> UpdateHardwareProfileAsync(
        HttpRequest httpRequest,
        UpdateHardwareProfileRequest request,
        OperatorLeaseManager leaseManager,
        ISerialPortDiscovery serialPortDiscovery,
        IAudioDeviceDiscovery audioDeviceDiscovery,
        AgentStationProfileStore stationStore,
        AgentEmergencyStopService emergencyStopService,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        try
        {
            string portName = request.PortName?.Trim().ToUpperInvariant() ?? string.Empty;
            if (!serialPortDiscovery.Discover().Any(device =>
                    device.PortName.Equals(portName, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException(
                    "The selected COM port was not found on the Agent computer.");
            }

            if (request.BaudRate is < 300 or > 921_600)
            {
                throw new ArgumentException("The CAT baud rate is invalid.");
            }

            IReadOnlyList<AudioDeviceInfo> devices = audioDeviceDiscovery.DiscoverActiveDevices();
            AudioDeviceInfo[] inputs = devices
                .Where(static device => device.Flow == AudioDeviceFlow.Input)
                .ToArray();
            AudioDeviceInfo? input = inputs.FirstOrDefault(device =>
                device.Id.Equals(request.AudioInputId, StringComparison.Ordinal));
            if (input is null)
            {
                throw new ArgumentException(
                    "The selected USB audio input was not found on the Agent computer.");
            }

            // Клиенты предыдущего протокола меняют только вход и CAT.
            bool changeOutput = request.CwAudioOutputId is not null;
            AudioDeviceInfo? output = null;
            if (changeOutput)
            {
                ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken).ConfigureAwait(false);
                if (station.RadioModelId != AgentStationProfileStore.XieguX6100ModelId)
                    throw new ArgumentException("Выбор выхода USB-CW доступен для X6100.");
                if (!string.IsNullOrEmpty(request.CwAudioOutputId))
                    output = devices.FirstOrDefault(device => device.Flow == AudioDeviceFlow.Output && device.Id == request.CwAudioOutputId)
                        ?? throw new ArgumentException("Выбранный USB-аудиовыход недоступен на станции.");
            }
            if (request.CwAudioOutputLevelPercent is < 1 or > 100 ||
                request.CwAudioOutputLevelPercent.HasValue && !changeOutput)
                throw new ArgumentException("Выберите аудиовыход и укажите уровень от 1 до 100%.");

            AgentEmergencyStopResult stop = await emergencyStopService.ExecuteAsync(
                    "hardware-profile")
                .ConfigureAwait(false);
            if (!stop.SafeStateConfirmed)
            {
                return Results.Json(
                    new { Error = "The profile was not changed because safe STOP was not confirmed." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            ActiveAgentStationProfile updated = await stationStore.UpdateHardwareAsync(
                    current => current with
                    {
                        PortName = portName,
                        BaudRate = request.BaudRate,
                        AudioInputIndex = Array.IndexOf(inputs, input) + 1,
                        AudioInputId = input.Id,
                        AudioInputDisplayName = input.DisplayName,
                        CwAudioOutputId = changeOutput ? output?.Id : current.CwAudioOutputId,
                        CwAudioOutputDisplayName = changeOutput ? output?.DisplayName : current.CwAudioOutputDisplayName,
                        CwAudioOutputLevelPercent = request.CwAudioOutputLevelPercent ?? current.CwAudioOutputLevelPercent
                    },
                    cancellationToken)
                .ConfigureAwait(false);
            AgentStatusResponse status = state.ResetForStationProfile(
                updated.RadioModelName, leaseManager.GetSummary(), updated.Hardware);
            eventHub.Publish(
                AgentEventType.StatusChanged,
                "The CAT and USB audio hardware profile was updated; RX remains stopped until restart.",
                status.Revision);
            return Results.Ok(CreateHardwareSettings(updated.RadioModelName, updated.Hardware));
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> UpdateTransmitBandsAsync(
        HttpRequest httpRequest,
        UpdateTransmitBandsRequest request,
        OperatorLeaseManager leaseManager,
        AgentStationProfileStore stationStore,
        QsoRobotArmManager armManager,
        Icom7100AgentRadioSession radioSession,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        try
        {
            string[] bands = TransmitBandPolicy.Normalize(request.BandNames);
            ActiveAgentStationProfile currentStation = await stationStore.GetActiveAsync(cancellationToken)
                .ConfigureAwait(false);
            Icom7100Settings current = currentStation.Hardware;
            Dictionary<string, int>? requestedLimits = request.PowerLimits?.ToDictionary(
                static limit => limit.BandName,
                static limit => limit.MaximumRfPowerLevel,
                StringComparer.OrdinalIgnoreCase);
            if (requestedLimits is not null && requestedLimits.Keys.Any(
                    name => !bands.Contains(name, StringComparer.OrdinalIgnoreCase)))
            {
                throw new ArgumentException(
                    "A power limit was specified for a band where TX is not allowed.");
            }

            IReadOnlyDictionary<string, int> limits = TransmitPowerLimitPolicy.Normalize(
                bands,
                requestedLimits ?? current.MaximumRfPowerLevelsByBand);
            await radioSession.RequestStopTransmissionAsync(cancellationToken)
                .ConfigureAwait(false);
            ActiveAgentStationProfile updated = await stationStore.UpdateHardwareAsync(
                    hardware => hardware with
                    {
                        AllowedTransmitBands = bands,
                        MaximumRfPowerLevelsByBand = limits
                    },
                    cancellationToken)
                .ConfigureAwait(false);
            armManager.Disarm();
            AgentStatusResponse status = state.SetRunMode(
                AgentRunMode.Manual,
                leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.QsoRobotDisarmed,
                "The TX band profile was updated and QSO robot permission was revoked.",
                status.Revision);
            return Results.Ok(CreateHardwareSettings(updated.RadioModelName, updated.Hardware));
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> UpdateOperatorProfileAsync(
        HttpRequest httpRequest,
        UpdateOperatorProfileRequest request,
        OperatorLeaseManager leaseManager,
        AgentStationProfileStore stationStore,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        try
        {
            OperatorProfile profile = new(
                request.Callsign,
                request.Name,
                request.Qth,
                request.Locator,
                request.Country,
                request.City);
            await stationStore.UpdateOperatorAsync(profile, cancellationToken).ConfigureAwait(false);
            AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.StatusChanged,
                "The local operator profile was updated.",
                status.Revision);
            return Results.Ok(
                new AgentOperatorProfile(
                    profile.Callsign,
                    profile.Name,
                    profile.Qth,
                    profile.Locator,
                    profile.Country,
                    profile.City));
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> GetLogbookAsync(
        int? limit,
        AgentStationLogbookStore logbook,
        CancellationToken cancellationToken)
    {
        int take = Math.Clamp(limit ?? 100, 1, 500);
        IReadOnlyList<AdifLogRecord> records = await logbook.ReadAsync(cancellationToken)
            .ConfigureAwait(false);
        AgentLogbookEntry[] entries = records
            .TakeLast(take)
            .Reverse()
            .Select(static record => new AgentLogbookEntry(
                record.StartedAtUtc,
                record.Callsign,
                record.FrequencyMegahertz,
                record.Mode,
                record.RstSent,
                record.RstReceived))
            .ToArray();
        return Results.Ok(new AgentLogbookResponse(records.Count, entries));
    }

    private static async Task<IResult> AppendQsoLogAsync(
        HttpRequest httpRequest,
        AppendQsoLogRequest request,
        OperatorLeaseManager leaseManager,
        AgentStationProfileStore stationStore,
        AgentStationLogbookStore logStore,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        OperatorProfile? profile = (await stationStore.GetActiveAsync(cancellationToken)
            .ConfigureAwait(false)).Operator;
        if (profile is null)
        {
            return Results.BadRequest(
                new { Error = "Configure the local operator profile first." });
        }

        try
        {
            QsoLogEntry entry = new(
                request.StartedAtUtc,
                request.Callsign,
                new RadioFrequency(request.FrequencyHz),
                request.RstSent,
                request.RstReceived);
            await logStore.AppendAsync(entry, profile.Callsign, cancellationToken)
                .ConfigureAwait(false);
            AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
            AgentLogbookEntry loggedQso = new(
                entry.StartedAtUtc,
                entry.Callsign,
                entry.Frequency.Megahertz,
                "CW",
                entry.RstSent,
                entry.RstReceived);
            eventHub.Publish(
                AgentEventType.QsoLogged,
                "The confirmed QSO was added to the private ADIF logbook.",
                status.Revision,
                loggedQso: loggedQso);
            return Results.Ok(loggedQso);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> CheckWorkedBeforeAsync(
        HttpRequest httpRequest,
        CheckWorkedBeforeRequest request,
        OperatorLeaseManager leaseManager,
        AgentWorkedBeforeService workedBefore,
        CancellationToken cancellationToken)
    {
        if (request.EffectiveReservationAction != WorkedReservationAction.Inspect &&
            !HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        try
        {
            return Results.Ok(await workedBefore.CheckAsync(request, cancellationToken)
                .ConfigureAwait(false));
        }
        catch (Exception exception) when (
            exception is ArgumentException or OverflowException)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static IResult GetDiagnostics(int? limit, AgentDiagnosticsCatalog catalog) =>
        Results.Ok(catalog.GetRecent(limit ?? 20));

    private static IResult AcquireLease(
        AcquireOperatorLeaseRequest request,
        OperatorLeaseManager leaseManager,
        QsoRobotArmManager armManager,
        AgentRuntimeState state,
        AgentEventHub eventHub)
    {
        try
        {
            OperatorLeaseSummary? currentLease = leaseManager.GetSummary();
            AgentStatusResponse currentStatus = state.GetSnapshot(currentLease);
            if (currentLease is null && !OperatorTakeoverPolicy.IsSafe(currentStatus))
            {
                return Results.Conflict(new
                {
                    Error = "radio_not_safe_for_takeover",
                    Message = "Agent has not confirmed a safe RX state. Use STOP before taking control."
                });
            }

            OperatorLeaseResponse lease = leaseManager.Acquire(
                request.ClientName,
                request.RequestedDurationSeconds);
            armManager.Disarm();
            state.SetRunMode(AgentRunMode.Manual, leaseManager.GetSummary());
            AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.OperatorLeaseAcquired,
                "The client acquired the operator lease.",
                status.Revision);
            return Results.Ok(lease);
        }
        catch (OperatorLeaseUnavailableException exception)
        {
            return Results.Conflict(new
            {
                Error = "operator_lease_unavailable",
                CurrentLease = exception.CurrentLease
            });
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static IResult RenewLease(
        HttpRequest httpRequest,
        RenewOperatorLeaseRequest request,
        OperatorLeaseManager leaseManager,
        AgentRuntimeState state,
        AgentEventHub eventHub)
    {
        string? token = GetLeaseToken(httpRequest);
        if (token is null)
        {
            return Results.Unauthorized();
        }

        try
        {
            OperatorLeaseResponse lease = leaseManager.Renew(token, request.RequestedDurationSeconds);
            AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.OperatorLeaseRenewed,
                "The operator lease was renewed.",
                status.Revision);
            return Results.Ok(lease);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Unauthorized();
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static IResult ReleaseLease(
        HttpRequest request,
        OperatorLeaseManager leaseManager,
        QsoRobotArmManager armManager,
        AgentRuntimeState state,
        AgentEventHub eventHub)
    {
        string? token = GetLeaseToken(request);
        if (token is null)
        {
            return Results.Unauthorized();
        }

        armManager.Disarm(token);
        state.SetRunMode(AgentRunMode.Manual, leaseManager.GetSummary());
        if (!leaseManager.Release(token))
        {
            return Results.Unauthorized();
        }

        AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
        eventHub.Publish(
            AgentEventType.OperatorLeaseReleased,
            "The operator lease was released.",
            status.Revision);
        return Results.NoContent();
    }

    private static async Task<IResult> Stop(
        HttpRequest httpRequest,
        AgentEmergencyStopService emergencyStopService,
        AgentWorkedBeforeService workedBefore)
    {
        string source = StopAuditSource.Normalize(
            httpRequest.Headers[AgentProtocol.ClientInstanceHeaderName].FirstOrDefault());
        AgentEmergencyStopResult result = await emergencyStopService
            .ExecuteAsync(source)
            .ConfigureAwait(false);
        await workedBefore.ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false);
        if (!result.SafeStateConfirmed)
        {
            return Results.Json(
                new { Error = "STOP completed, but a safe RX state was not confirmed." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return Results.Accepted(value: result.Response);
    }

    private static IResult GetOperatorHandoff(OperatorLeaseManager leaseManager) =>
        Results.Ok(leaseManager.GetHandoffSummary());

    private static IResult RequestOperatorHandoff(
        RequestOperatorHandoffRequest request,
        OperatorLeaseManager leaseManager,
        AgentRuntimeState state,
        AgentEventHub eventHub)
    {
        try
        {
            OperatorHandoffTicket ticket = leaseManager.RequestHandoff(
                request.ClientName,
                request.RequestedDurationSeconds);
            AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.OperatorHandoffRequested,
                "A viewer requested control handoff.",
                status.Revision);
            return Results.Ok(ticket);
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { Error = exception.Message });
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> ApproveOperatorHandoffAsync(
        HttpRequest httpRequest,
        ResolveOperatorHandoffRequest request,
        OperatorLeaseManager leaseManager,
        QsoRobotArmManager armManager,
        AgentRuntimeState state,
        AgentEventHub eventHub,
        AgentAudioMonitorSession audioSession,
        Icom7100AgentRadioSession radioSession)
    {
        string? ownerToken = GetLeaseToken(httpRequest);
        if (ownerToken is null ||
            !leaseManager.CanResolveHandoff(ownerToken, request.RequestId))
        {
            return Results.Unauthorized();
        }

        armManager.Disarm();
        await radioSession.RequestStopTransmissionAsync(CancellationToken.None)
            .ConfigureAwait(false);
        AgentStatusResponse audioStatus = await audioSession
            .StopAsync(CancellationToken.None)
            .ConfigureAwait(false);
        AgentStatusResponse radioStatus = await radioSession
            .DisconnectAsync(CancellationToken.None)
            .ConfigureAwait(false);
        bool safeStateConfirmed = !audioStatus.Audio.IsMonitoring &&
            !radioStatus.Radio.IsTransmitting &&
            radioStatus.Radio.ConnectionState != AgentDeviceConnectionState.Faulted;
        AgentStatusResponse stopped = state.RequestStop(
            leaseManager.GetSummary(),
            safeStateConfirmed);
        if (!safeStateConfirmed)
        {
            eventHub.Publish(
                AgentEventType.Error,
                "Control handoff was cancelled because a safe RX state was not confirmed.",
                stopped.Revision);
            return Results.Json(
                new { Error = "A safe RX state was not confirmed; control was not transferred." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            OperatorHandoffSummary handoff = leaseManager.ApproveHandoff(
                ownerToken,
                request.RequestId);
            AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.OperatorHandoffResolved,
                "Control handoff was approved; the Agent is stopped in a safe state.",
                status.Revision);
            return Results.Ok(handoff);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Unauthorized();
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { Error = exception.Message });
        }
    }

    private static IResult DenyOperatorHandoff(
        HttpRequest httpRequest,
        ResolveOperatorHandoffRequest request,
        OperatorLeaseManager leaseManager,
        AgentRuntimeState state,
        AgentEventHub eventHub)
    {
        string? ownerToken = GetLeaseToken(httpRequest);
        if (ownerToken is null)
        {
            return Results.Unauthorized();
        }

        try
        {
            OperatorHandoffSummary handoff = leaseManager.DenyHandoff(
                ownerToken,
                request.RequestId);
            AgentStatusResponse status = state.NotifyExternalChange(leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.OperatorHandoffResolved,
                "The current operator denied control handoff.",
                status.Revision);
            return Results.Ok(handoff);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Unauthorized();
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { Error = exception.Message });
        }
    }

    private static IResult ClaimOperatorHandoff(
        HttpRequest httpRequest,
        OperatorLeaseManager leaseManager)
    {
        string? claimToken = httpRequest.Headers[AgentProtocol.HandoffClaimHeaderName]
            .FirstOrDefault();
        if (string.IsNullOrWhiteSpace(claimToken))
        {
            return Results.Unauthorized();
        }

        try
        {
            return Results.Ok(leaseManager.ClaimHandoff(claimToken));
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Unauthorized();
        }
    }

    private static async Task<IResult> SendCwAsync(
        HttpRequest httpRequest,
        SendCwRequest request,
        OperatorLeaseManager leaseManager,
        QsoRobotArmManager armManager,
        AgentRuntimeState state,
        AgentStationProfileStore stationStore,
        AgentAudioMonitorSession audioSession,
        Icom7100AgentRadioSession radioSession,
        AgentTransmissionGuard transmissionGuard,
        StationSessionService sessions,
        AgentEventHub eventHub,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(httpRequest, leaseManager))
        {
            return Results.Unauthorized();
        }

        ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);
        OperatorProfile? operatorProfile = station.Operator;
        if (operatorProfile is null)
        {
            return Results.BadRequest(
                new { Error = "Configure the local operator profile first." });
        }

        try
        {
            Icom7100AgentRadioSession.ValidateSendCwRequest(request);
            Icom7100Settings hardware = station.Hardware;
            TransmitBandPolicy.EnsureAllowed(
                hardware.AllowedTransmitBands,
                new RadioFrequency(request.FrequencyHz));
            TransmitPowerLimitPolicy.EnsureWithinLimit(
                hardware.AllowedTransmitBands,
                hardware.MaximumRfPowerLevelsByBand,
                new RadioFrequency(request.FrequencyHz),
                request.RfPowerLevel);
            using AgentTransmissionGuard.Transmission transmission = transmissionGuard.Begin(
                GetLeaseToken(httpRequest)!, cancellationToken);
            armManager.Disarm();
            state.SetRunMode(AgentRunMode.Manual, leaseManager.GetSummary());
            long? audioGeneration = null;
            bool receptionWasStarted = !state.GetSnapshot(leaseManager.GetSummary()).Audio.IsMonitoring;
            bool readyToTransmit = false;
            bool transmitIntentRecorded = false;
            bool transmitConfirmed = false;
            SendCwResponse response;
            try
            {
                if (receptionWasStarted)
                {
                    audioGeneration = await audioSession.GetStopGenerationAsync(transmission.Cancellation).ConfigureAwait(false);
                    try
                    {
                        await PrepareManualReceiveAsync(request, GetLeaseToken(httpRequest)!, audioGeneration.Value,
                            audioSession, radioSession, leaseManager, transmission.Cancellation).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is IOException or TimeoutException ||
                        exception is InvalidOperationException and not ReceiveNotReadyException)
                    {
                        throw new ReceiveNotReadyException("CW не передан: не удалось подготовить приём ответа. Проверьте CAT, частоту и аудиовход станции.");
                    }
                }
                audioGeneration = await audioSession.SuspendForTransmissionAsync(transmission.Cancellation).ConfigureAwait(false);
                if (audioGeneration is null)
                    throw new ReceiveNotReadyException("Приём остановлен до передачи. CW не передан; включите приём и повторите команду.");
                EnsureTransmissionControl(GetLeaseToken(httpRequest)!, leaseManager, transmission.Cancellation);
                readyToTransmit = true;
                await sessions.RecordTransmitIntentAsync(request, transmission.Cancellation).ConfigureAwait(false);
                transmitIntentRecorded = true;
                EnsureTransmissionControl(GetLeaseToken(httpRequest)!, leaseManager, transmission.Cancellation);
                response = await radioSession.SendCwAsync(request, transmission.Cancellation).ConfigureAwait(false);
                transmitConfirmed = response.Accepted && response.RadioStateRestored;
                if (response.Accepted && response.RadioStateRestored)
                    await sessions.RecordTransmittedAsync(request.Text, request.FrequencyHz, CancellationToken.None).ConfigureAwait(false);
                else await sessions.RecordTransmissionInterruptedAsync().ConfigureAwait(false);
            }
            catch
            {
                if (transmitIntentRecorded)
                    await sessions.RecordTransmissionInterruptedAsync().ConfigureAwait(false);
                throw;
            }
            finally
            {
                bool cancelled = transmission.Cancellation.IsCancellationRequested || !leaseManager.IsOwner(GetLeaseToken(httpRequest)!);
                try
                {
                    if ((cancelled || !readyToTransmit && receptionWasStarted) && audioGeneration is long generation)
                    {
                        if (state.GetSnapshot(leaseManager.GetSummary()).Audio.IsMonitoring)
                            await audioSession.StopAsync(generation, CancellationToken.None).ConfigureAwait(false);
                    }
                    else if (readyToTransmit)
                    {
                        await ResumeReceptionIfSafeAsync(audioGeneration, audioSession, radioSession, state, leaseManager)
                            .ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (exception is IOException or InvalidOperationException or TimeoutException)
                {
                    // Подтверждённую передачу нельзя превратить в «не передано» из-за отказа аудио после TX.
                    AgentAudioStatus audio = state.GetSnapshot(leaseManager.GetSummary()).Audio;
                    AgentStatusResponse fault = state.UpdateAudio(audio with
                    {
                        ConnectionState = AgentDeviceConnectionState.Faulted,
                        LastError = transmitConfirmed
                            ? "Передача завершена; приём звука не восстановлен. Проверьте аудиовход станции. Не повторяйте передачу автоматически."
                            : "Приём звука не восстановлен. Проверьте состояние трансивера и аудиовход станции."
                    }, leaseManager.GetSummary());
                    eventHub.Publish(AgentEventType.Warning, fault.Audio.LastError!, fault.Revision, code: AgentEventCodes.AudioFaulted);
                }
            }
            AgentStatusResponse completed = state.GetSnapshot(leaseManager.GetSummary());
            bool receptionReady = completed.Audio.IsMonitoring &&
                completed.Audio.ConnectionState == AgentDeviceConnectionState.Connected &&
                completed.Radio.ConnectionState == AgentDeviceConnectionState.Connected &&
                !completed.Radio.IsTransmitting && !radioSession.SafeRxUnconfirmed;
            return Results.Ok(response with
            {
                ReceptionReady = receptionReady,
                ReceptionWarning = receptionReady
                    ? null : response.Accepted
                        ? "Передача завершена, но приём звука выключен или недоступен. Не повторяйте передачу автоматически; проверьте состояние станции."
                        : "Передача прервана; приём звука выключен или недоступен. Проверьте состояние станции."
            });
        }
        catch (ReceiveNotReadyException exception)
        {
            return Results.BadRequest(new { Code = AgentProtocol.ReceiveNotReadyErrorCode, Error = exception.Message });
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Unauthorized();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
        catch (TimeoutException exception)
        {
            return Results.Json(
                new { Error = exception.Message },
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (OperationCanceledException)
        {
            return Results.Conflict(new
            {
                Error = "CW transmission stopped before completion; radio restoration was requested."
            });
        }
    }

    private sealed class ReceiveNotReadyException(string message) : InvalidOperationException(message);

    private static void EnsureTransmissionControl(string token, OperatorLeaseManager leases, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!leases.IsOwner(token)) throw new UnauthorizedAccessException("Управление станцией освобождено; передача отменена.");
    }

    private static async Task PrepareManualReceiveAsync(SendCwRequest request, string leaseToken, long audioGeneration,
        AgentAudioMonitorSession audio, Icom7100AgentRadioSession radio, OperatorLeaseManager leases,
        CancellationToken cancellationToken)
    {
        EnsureTransmissionControl(leaseToken, leases, cancellationToken);
        AgentStatusResponse connected = await radio.ConnectAsync(cancellationToken).ConfigureAwait(false);
        if (connected.Radio.ConnectionState != AgentDeviceConnectionState.Connected || connected.Radio.IsTransmitting || radio.SafeRxUnconfirmed)
            throw new ReceiveNotReadyException("CW не передан: трансивер не подключён или безопасный приём не подтверждён. Проверьте CAT и выполните STOP при необходимости.");
        EnsureTransmissionControl(leaseToken, leases, cancellationToken);
        // Первый CQ создаёт постоянный приём на своей частоте; исходная настройка радио остаётся для STOP/restore.
        AgentStatusResponse configured = await radio.ConfigureReceiveAsync(new(request.FrequencyHz, AgentRadioMode.Cw), cancellationToken)
            .ConfigureAwait(false);
        if (configured.Radio.ConnectionState != AgentDeviceConnectionState.Connected || configured.Radio.IsTransmitting)
            throw new ReceiveNotReadyException("CW не передан: трансивер не подтвердил настройку приёма на частоте команды.");
        EnsureTransmissionControl(leaseToken, leases, cancellationToken);
        AgentStatusResponse monitoring = await audio.StartAsync(audioGeneration, cancellationToken).ConfigureAwait(false);
        if (!monitoring.Audio.IsMonitoring || monitoring.Audio.ConnectionState != AgentDeviceConnectionState.Connected)
            throw new ReceiveNotReadyException("CW не передан: не удалось включить приём ответа. Проверьте выбранный аудиовход станции и подключение USB; затем повторите команду.");
        EnsureTransmissionControl(leaseToken, leases, cancellationToken);
    }

    private static async Task<IResult> SendQsoRobotCwAsync(
        HttpRequest httpRequest,
        SendCwRequest request,
        OperatorLeaseManager leaseManager,
        AgentStationProfileStore stationStore,
        QsoRobotArmManager armManager,
        AgentRuntimeState state,
        AgentAudioMonitorSession audioSession,
        Icom7100AgentRadioSession radioSession,
        AgentTransmissionGuard transmissionGuard,
        StationSessionService sessions,
        AgentEventHub channel,
        CancellationToken cancellationToken)
    {
        string? token = GetLeaseToken(httpRequest);
        if (token is null || !leaseManager.IsOwner(token))
        {
            return Results.Unauthorized();
        }

        ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);
        OperatorProfile? operatorProfile = station.Operator;
        if (operatorProfile is null)
        {
            return Results.BadRequest(
                new { Error = "Configure the local operator profile first." });
        }

        bool authorizationConsumed = false;
        try
        {
            Icom7100AgentRadioSession.ValidateRobotSendCwRequest(request);
            Icom7100Settings hardware = station.Hardware;
            TransmitBandPolicy.EnsureAllowed(
                hardware.AllowedTransmitBands,
                new RadioFrequency(request.FrequencyHz));
            TransmitPowerLimitPolicy.EnsureWithinLimit(
                hardware.AllowedTransmitBands,
                hardware.MaximumRfPowerLevelsByBand,
                new RadioFrequency(request.FrequencyHz),
                request.RfPowerLevel);
            using AgentTransmissionGuard.Transmission transmission = transmissionGuard.Begin(token, cancellationToken);
            if (CqMessageParser.TryGetCallingStation(request.Text, out _) && channel.IsChannelBusy(TimeSpan.FromSeconds(2)))
            {
                armManager.Disarm();
                return Results.Conflict(new { Error = "Частота занята. Общий вызов отменён." });
            }
            QsoRobotArmStatus remaining = armManager.AuthorizeAndConsume(token, request);
            authorizationConsumed = true;
            await sessions.RecordTransmitIntentAsync(request, transmission.Cancellation).ConfigureAwait(false);
            long? audioGeneration = null;
            SendCwResponse response;
            try
            {
                audioGeneration = await audioSession.SuspendForTransmissionAsync(transmission.Cancellation).ConfigureAwait(false);
                response = await radioSession.SendRobotCwAsync(request, transmission.Cancellation).ConfigureAwait(false);
                if (response.Accepted && response.RadioStateRestored)
                    await sessions.RecordTransmittedAsync(request.Text, request.FrequencyHz, CancellationToken.None).ConfigureAwait(false);
                else await sessions.RecordTransmissionInterruptedAsync().ConfigureAwait(false);
            }
            catch
            {
                await sessions.RecordTransmissionInterruptedAsync().ConfigureAwait(false);
                throw;
            }
            finally
            {
                await ResumeReceptionIfSafeAsync(audioGeneration, audioSession, radioSession, state, leaseManager)
                    .ConfigureAwait(false);
            }
            if (!response.Accepted)
            {
                armManager.Disarm();
            }

            if (!response.Accepted || !remaining.IsArmed)
            {
                state.SetRunMode(AgentRunMode.Manual, leaseManager.GetSummary());
            }

            return Results.Ok(response);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Unauthorized();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            if (authorizationConsumed)
            {
                armManager.Disarm();
                state.SetRunMode(AgentRunMode.Manual, leaseManager.GetSummary());
            }

            return Results.BadRequest(new { Error = exception.Message });
        }
        catch (TimeoutException exception)
        {
            armManager.Disarm();
            state.SetRunMode(AgentRunMode.Manual, leaseManager.GetSummary());
            return Results.Json(
                new { Error = exception.Message },
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (OperationCanceledException)
        {
            armManager.Disarm();
            state.SetRunMode(AgentRunMode.Manual, leaseManager.GetSummary());
            return Results.Conflict(new
            {
                Error = "Robot CW transmission stopped before completion; radio restoration was requested."
            });
        }
    }

    private static async Task<IResult> ConnectRadioAsync(
        HttpRequest request,
        OperatorLeaseManager leaseManager,
        Icom7100AgentRadioSession radioSession,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(request, leaseManager))
        {
            return Results.Unauthorized();
        }

        AgentStatusResponse status = await radioSession.ConnectAsync(cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(status);
    }

    private static async Task<IResult> RefreshRadioAsync(
        HttpRequest request,
        OperatorLeaseManager leaseManager,
        Icom7100AgentRadioSession radioSession,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(request, leaseManager))
        {
            return Results.Unauthorized();
        }

        AgentStatusResponse status = await radioSession.RefreshAsync(cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(status);
    }

    private static async Task<IResult> ConfigureReceiveAsync(
        HttpRequest request,
        ConfigureReceiveRequest configuration,
        OperatorLeaseManager leaseManager,
        Icom7100AgentRadioSession radioSession,
        AgentAudioMonitorSession audioSession,
        AgentRuntimeState state,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(request, leaseManager))
        {
            return Results.Unauthorized();
        }

        long? audioGeneration = null;
        try
        {
            audioGeneration = await audioSession.SuspendForRadioChangeAsync(cancellationToken).ConfigureAwait(false);
            AgentStatusResponse status = await radioSession.ConfigureReceiveAsync(
                    configuration,
                    cancellationToken)
                .ConfigureAwait(false);
            return Results.Ok(status);
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { Error = exception.Message });
        }
        finally
        {
            await ResumeReceptionIfSafeAsync(audioGeneration, audioSession, radioSession, state, leaseManager)
                .ConfigureAwait(false);
        }
    }

    private static async Task ResumeReceptionIfSafeAsync(long? generation, AgentAudioMonitorSession audioSession,
        Icom7100AgentRadioSession radioSession, AgentRuntimeState state, OperatorLeaseManager leaseManager)
    {
        AgentRadioStatus radio = state.GetSnapshot(leaseManager.GetSummary()).Radio;
        if (generation is long expected && radioSession.IsConnected && !radioSession.SafeRxUnconfirmed &&
            !radio.IsTransmitting && radio.ConnectionState == AgentDeviceConnectionState.Connected)
            await audioSession.StartAsync(expected, CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task<IResult> StartReceiveWithoutLeaseAsync(
        ConfigureReceiveRequest configuration,
        OperatorLeaseManager leaseManager,
        AgentRuntimeState state,
        AgentStationProfileStore stationStore,
        Icom7100AgentRadioSession radioSession,
        AgentAudioMonitorSession audioSession,
        CancellationToken cancellationToken)
    {
        AgentStatusResponse current = state.GetSnapshot(leaseManager.GetSummary());
        if (current.OperatorLease is not null)
        {
            if (current.Audio.IsMonitoring) return Results.Ok(current);
            return Results.Conflict(new
            {
                Code = "receive.operator_busy",
                Error = "The station operator currently has control. Observe the active receive state or try again after control is released."
            });
        }
        if (current.Radio.IsTransmitting || current.Activity == AgentActivity.Faulted ||
            radioSession.SafeRxUnconfirmed)
            return Results.Conflict(new
            {
                Error = "Receive cannot start because safe RX is not confirmed. Use STOP and inspect the station."
            });

        try
        {
            if (current.Audio.IsMonitoring)
            {
                await audioSession.StopAsync(cancellationToken).ConfigureAwait(false);
            }

            AgentStatusResponse connected = await radioSession.ConnectAsync(cancellationToken)
                .ConfigureAwait(false);
            if (connected.Radio.ConnectionState != AgentDeviceConnectionState.Connected)
                return Results.Conflict(new { Error = connected.Radio.LastError ?? "The radio did not connect." });
            AgentStatusResponse configured = await radioSession
                .ConfigureReceiveAsync(configuration, cancellationToken)
                .ConfigureAwait(false);
            if (configured.Radio.ConnectionState != AgentDeviceConnectionState.Connected)
                return Results.Conflict(new { Error = configured.Radio.LastError ?? "The receiver was not configured." });
            AgentStatusResponse monitoring = await audioSession.StartAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!monitoring.Audio.IsMonitoring)
                return Results.Conflict(new { Error = monitoring.Audio.LastError ?? "The audio monitor did not start." });
            await stationStore.UpdateHardwareAsync(
                    hardware => hardware with
                    {
                        LastReceiveFrequencyHz = configuration.FrequencyHz,
                        LastReceiveMode = configuration.Mode.ToString()
                    },
                    cancellationToken)
                .ConfigureAwait(false);
            return Results.Ok(monitoring);
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { Error = exception.Message });
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or TimeoutException)
        {
            try
            {
                await audioSession.StopAsync(CancellationToken.None).ConfigureAwait(false);
                await radioSession.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception cleanupException) when (cleanupException is IOException or InvalidOperationException or TimeoutException)
            {
                return Results.Conflict(new
                {
                    Error = $"{exception.Message} Safe receive restoration also failed: {cleanupException.Message}"
                });
            }

            return Results.Conflict(new { Error = exception.Message });
        }
    }

    private static async Task<IResult> DisconnectRadioAsync(
        HttpRequest request,
        OperatorLeaseManager leaseManager,
        QsoRobotArmManager armManager,
        AgentRuntimeState state,
        Icom7100AgentRadioSession radioSession,
        AgentAudioMonitorSession audioSession,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(request, leaseManager))
        {
            return Results.Unauthorized();
        }

        armManager.Disarm();
        state.SetRunMode(AgentRunMode.Manual, leaseManager.GetSummary());
        await audioSession.StopAsync(cancellationToken).ConfigureAwait(false);
        AgentStatusResponse status = await radioSession.DisconnectAsync(cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(status);
    }

    private static async Task<IResult> StartAudioMonitorAsync(
        HttpRequest request,
        OperatorLeaseManager leaseManager,
        AgentAudioMonitorSession audioSession,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(request, leaseManager))
        {
            return Results.Unauthorized();
        }

        AgentStatusResponse status = await audioSession.StartAsync(cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(status);
    }

    private static async Task<IResult> StopAudioMonitorAsync(
        HttpRequest request,
        OperatorLeaseManager leaseManager,
        AgentAudioMonitorSession audioSession,
        CancellationToken cancellationToken)
    {
        if (!HasValidLease(request, leaseManager))
        {
            return Results.Unauthorized();
        }

        AgentStatusResponse status = await audioSession.StopAsync(cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(status);
    }

    private static async Task StreamEventsAsync(
        HttpContext context,
        AgentEventHub eventHub,
        JsonSerializerOptions jsonOptions)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        bool liveCw = context.Request.Query["features"].ToString().Split(',')
            .Contains("live-cw", StringComparer.OrdinalIgnoreCase);
        bool robotEvents = context.Request.Query["features"].ToString().Split(',')
            .Contains("robot-events", StringComparer.OrdinalIgnoreCase);
        DateTimeOffset? replayAfter = robotEvents && DateTimeOffset.TryParse(context.Request.Query["replayAfter"],
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out DateTimeOffset timestamp)
            ? timestamp : null;
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache, no-store";
        context.Response.Headers.Append("X-Accel-Buffering", "no");
        await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        await using IAsyncEnumerator<AgentEvent> subscription = eventHub.Subscribe(robotEvents, replayAfter, lifetime.Token)
            .GetAsyncEnumerator(lifetime.Token);
        Task<bool> next = subscription.MoveNextAsync().AsTask();
        try
        {
            await context.Response.WriteAsync(": connected\n\n", context.RequestAborted).ConfigureAwait(false);
            await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
            using PeriodicTimer heartbeat = new(TimeSpan.FromSeconds(15));
            Task<bool> tick = heartbeat.WaitForNextTickAsync(lifetime.Token).AsTask();
            while (!lifetime.IsCancellationRequested)
            {
                Task completed = await Task.WhenAny(next, tick).ConfigureAwait(false);
                if (completed == next)
                {
                    if (!await next.ConfigureAwait(false)) break;
                    AgentEvent agentEvent = subscription.Current;
                    if (!liveCw && agentEvent.Type == AgentEventType.CwReceptionUpdated)
                    {
                        next = subscription.MoveNextAsync().AsTask();
                        continue;
                    }
                    string json = JsonSerializer.Serialize(agentEvent, jsonOptions);
                    await context.Response.WriteAsync(
                        $"id: {agentEvent.Sequence}\nevent: {agentEvent.Type}\ndata: {json}\n\n",
                        context.RequestAborted).ConfigureAwait(false);
                    next = subscription.MoveNextAsync().AsTask();
                }
                else
                {
                    if (!await tick.ConfigureAwait(false)) break;
                    await context.Response.WriteAsync(": keep-alive\n\n", context.RequestAborted).ConfigureAwait(false);
                    tick = heartbeat.WaitForNextTickAsync(lifetime.Token).AsTask();
                }
                await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
            }
        }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            try { await next.ConfigureAwait(false); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }
    }

    private static string? GetLeaseToken(HttpRequest request) =>
        request.Headers.TryGetValue(AgentProtocol.LeaseHeaderName, out Microsoft.Extensions.Primitives.StringValues value)
            ? value.FirstOrDefault()
            : null;

    private static bool HasValidLease(HttpRequest request, OperatorLeaseManager leaseManager)
    {
        string? token = GetLeaseToken(request);
        return token is not null && leaseManager.IsOwner(token);
    }

    private static AgentHardwareSettings CreateHardwareSettings(
        string radioModelName,
        Icom7100Settings? hardware) =>
        new(
            radioModelName,
            hardware?.PortName,
            hardware?.BaudRate ?? 19_200,
            hardware?.AudioInputDisplayName,
            !string.IsNullOrWhiteSpace(hardware?.AudioInputId) ||
                hardware?.AudioInputIndex is not null,
            TransmitBandPolicy.Normalize(hardware?.AllowedTransmitBands),
            TransmitPowerLimitPolicy.Normalize(
                    hardware?.AllowedTransmitBands,
                    hardware?.MaximumRfPowerLevelsByBand)
                .Select(static pair => new AgentTransmitBandPowerLimit(pair.Key, pair.Value))
                .ToArray(),
            SupportsHumanizedCwTiming: true,
            CwAudioOutputDisplayName: hardware?.CwAudioOutputDisplayName,
            CwAudioOutputLevelPercent: hardware?.CwAudioOutputLevelPercent ?? 10);
}
