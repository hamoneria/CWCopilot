using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class AgentApiClientTests
{
    [Fact]
    public async Task ReadsTypedStatusWithoutExposingTransportDetails()
    {
        AgentStatusResponse expected = new(
            AgentProtocol.Version,
            Revision: 7,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            AgentRunMode.Manual,
            AgentActivity.Idle,
            new AgentRadioStatus(
                "Synthetic Radio",
                AgentDeviceConnectionState.Disconnected,
                FrequencyHz: null,
                Mode: null,
                IsTransmitting: false,
                TransmitInterlockEnabled: true,
                LastError: null),
            new AgentAudioStatus(
                AgentDeviceConnectionState.Disconnected,
                InputDisplayName: null,
                IsMonitoring: false,
                LastError: null),
            OperatorLease: null);
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient, new Uri("http://127.0.0.1:7310"));

        AgentStatusResponse actual = await client.GetStatusAsync();

        Assert.Equal(expected, actual);
        Assert.Equal("/api/v1/status", handler.LastRequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task RemoteAccessTokenIsSentOnlyInDedicatedHeader()
    {
        RecordingHandler handler = new(CreateStatus());
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(
            httpClient,
            new Uri("http://192.0.2.10:7310"),
            "synthetic-remote-access-token-000000000000");

        await client.GetStatusAsync();

        Assert.Equal(
            "synthetic-remote-access-token-000000000000",
            handler.LastAccessToken);
        Assert.DoesNotContain("token", handler.LastRequestUri?.Query ?? string.Empty);
    }

    [Fact]
    public async Task ClientInstanceIsSentOnlyInDedicatedHeader()
    {
        RecordingHandler handler = new(CreateStatus());
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(
            httpClient,
            clientInstance: "desktop-a1b2c3");

        await client.GetStatusAsync();

        Assert.Equal("desktop-a1b2c3", handler.LastClientInstance);
        Assert.DoesNotContain("desktop", handler.LastRequestUri?.Query ?? string.Empty);
    }

    [Fact]
    public async Task EventStreamUsesDedicatedClientWithSameIdentityHeaders()
    {
        RecordingHandler commandHandler = new(CreateStatus());
        EventStreamHandler eventHandler = new();
        using HttpClient commandClient = new(commandHandler)
        {
            Timeout = TimeSpan.FromMilliseconds(1)
        };
        using HttpClient eventClient = new(eventHandler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        AgentApiClient client = new(
            commandClient,
            accessToken: "synthetic-event-access-token-000000000000",
            clientInstance: "desktop-a1b2c3",
            eventHttpClient: eventClient);

        AgentEvent? received = null;
        await foreach (AgentEvent agentEvent in client.WatchEventsAsync())
        {
            received = agentEvent;
        }

        Assert.NotNull(received);
        Assert.Equal(17, received.Sequence);
        Assert.Equal("/api/v1/events", eventHandler.LastRequestUri?.AbsolutePath);
        Assert.Equal(
            "synthetic-event-access-token-000000000000",
            eventHandler.LastAccessToken);
        Assert.Equal("desktop-a1b2c3", eventHandler.LastClientInstance);
        Assert.Null(commandHandler.LastRequestUri);
    }

    [Fact]
    public async Task EmptyOptionalHandoffResponseIsReadAsNoPendingRequest()
    {
        using HttpClient httpClient = new(new EmptyHandler());
        AgentApiClient client = new(httpClient);

        OperatorHandoffSummary? handoff = await client.GetOperatorHandoffAsync();

        Assert.Null(handoff);
    }

    [Fact]
    public async Task RadioConnectSendsLeaseOnlyInHeader()
    {
        AgentStatusResponse expected = CreateStatus();
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        await client.ConnectRadioAsync("synthetic-secret-token");

        Assert.Equal("/api/v1/radio/connect", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal(string.Empty, handler.LastRequestUri?.Query);
        Assert.Equal("synthetic-secret-token", handler.LastLeaseToken);
    }

    [Fact]
    public async Task AudioStartSendsLeaseOnlyInHeader()
    {
        RecordingHandler handler = new(CreateStatus());
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        await client.StartAudioMonitorAsync("synthetic-secret-token");

        Assert.Equal("/api/v1/audio/monitor/start", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal(string.Empty, handler.LastRequestUri?.Query);
        Assert.Equal("synthetic-secret-token", handler.LastLeaseToken);
    }

    [Fact]
    public async Task ReadsSettingsWithoutReturningPrivateAudioEndpointId()
    {
        AgentSettingsResponse expected = new(
            new AgentOperatorProfile(
                "XX0TEST",
                "TESTOP",
                "TESTVILLE",
                "AA00AA",
                "TESTLAND",
                "SAMPLE CITY"),
            new AgentHardwareSettings(
                "Synthetic Radio",
                "COM999",
                19_200,
                "Synthetic USB Audio",
                HasSavedAudioInput: true,
                ["20 m"]));
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        AgentSettingsResponse actual = await client.GetSettingsAsync();

        Assert.Equal(expected.Operator, actual.Operator);
        Assert.Equal(
            expected.Hardware with { AllowedTransmitBands = null },
            actual.Hardware with { AllowedTransmitBands = null });
        Assert.Equal(["20 m"], actual.Hardware.AllowedTransmitBands);
        Assert.Equal("/api/v1/settings", handler.LastRequestUri?.AbsolutePath);
        Assert.DoesNotContain("endpoint", handler.LastResponseJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OperatorUpdateUsesPutAndLeaseHeader()
    {
        AgentOperatorProfile expected = new(
            "XX0TEST",
            "TESTOP",
            "TESTVILLE",
            "AA00AA",
            "TESTLAND",
            "SAMPLE CITY");
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        await client.UpdateOperatorProfileAsync(
            "synthetic-secret-token",
            new UpdateOperatorProfileRequest("XX0TEST"));

        Assert.Equal(HttpMethod.Put, handler.LastMethod);
        Assert.Equal("/api/v1/settings/operator", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal("synthetic-secret-token", handler.LastLeaseToken);
    }

    [Fact]
    public async Task StationCatalogUpdateIsTransactionalPutWithLeaseHeader()
    {
        AgentStationProfilesResponse expected = new(
            "station-local",
            [
                new AgentStationProfileSummary(
                    "station-local",
                    "Локальная станция",
                    "xiegu-x6100",
                    "Xiegu X6100",
                    IsActive: true,
                    Callsign: "XX0TEST",
                    HardwareConfigured: true)
            ]);
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        AgentStationProfilesResponse actual = await client.ApplyStationProfilesAsync(
            "synthetic-secret-token",
            new ApplyAgentStationProfilesRequest(
                "station-local",
                [
                    new AgentStationProfileDefinition(
                        "station-local",
                        "Локальная станция",
                        "xiegu-x6100")
                ]));

        Assert.Equal(expected.ActiveProfileId, actual.ActiveProfileId);
        Assert.Equal(expected.Profiles, actual.Profiles);
        Assert.Equal(HttpMethod.Put, handler.LastMethod);
        Assert.Equal("/api/v1/settings/stations", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal("synthetic-secret-token", handler.LastLeaseToken);
    }

    [Fact]
    public async Task HardwareDiscoveryUsesViewerEndpoint()
    {
        AgentHardwareDiscoveryResponse expected = new(
            ["COM999"],
            [
                new AgentAudioInputOption(
                    "synthetic-audio-primary",
                    "Synthetic USB Audio",
                    IsDefault: true)
            ],
            "COM999",
            19_200,
            "synthetic-audio-primary");
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        AgentHardwareDiscoveryResponse actual = await client.GetHardwareDiscoveryAsync();

        Assert.Equal(expected.SerialPorts, actual.SerialPorts);
        Assert.Equal(expected.AudioInputs, actual.AudioInputs);
        Assert.Equal(expected.SavedPortName, actual.SavedPortName);
        Assert.Equal(expected.SavedBaudRate, actual.SavedBaudRate);
        Assert.Equal(expected.SavedAudioInputId, actual.SavedAudioInputId);
        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal(
            "/api/v1/settings/hardware/discovery",
            handler.LastRequestUri?.AbsolutePath);
        Assert.Null(handler.LastLeaseToken);
    }

    [Fact]
    public async Task HardwareProfileUpdateUsesPutAndLeaseHeader()
    {
        AgentHardwareSettings expected = new(
            "Synthetic Radio",
            "COM999",
            38_400,
            "Synthetic USB Audio",
            HasSavedAudioInput: true,
            ["20 m"],
            [new AgentTransmitBandPowerLimit("20 m", 128)]);
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        AgentHardwareSettings actual = await client.UpdateHardwareProfileAsync(
            "synthetic-secret-token",
            new UpdateHardwareProfileRequest(
                "COM999",
                38_400,
                "synthetic-audio-primary"));

        Assert.Equal(expected.RadioModel, actual.RadioModel);
        Assert.Equal(expected.PortName, actual.PortName);
        Assert.Equal(expected.BaudRate, actual.BaudRate);
        Assert.Equal(expected.AudioInputDisplayName, actual.AudioInputDisplayName);
        Assert.Equal(expected.HasSavedAudioInput, actual.HasSavedAudioInput);
        Assert.Equal(expected.AllowedTransmitBands, actual.AllowedTransmitBands);
        Assert.Equal(HttpMethod.Put, handler.LastMethod);
        Assert.Equal("/api/v1/settings/hardware", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal("synthetic-secret-token", handler.LastLeaseToken);
    }

    [Fact]
    public async Task TransmitBandUpdateUsesDedicatedLeaseProtectedEndpoint()
    {
        AgentHardwareSettings expected = new(
            "Synthetic Radio",
            "COM999",
            19_200,
            "Synthetic USB Audio",
            HasSavedAudioInput: true,
            ["20 m"],
            [new AgentTransmitBandPowerLimit("20 m", 128)]);
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        AgentHardwareSettings actual = await client.UpdateTransmitBandsAsync(
            "synthetic-secret-token",
            new UpdateTransmitBandsRequest(
                ["20 m"],
                [new AgentTransmitBandPowerLimit("20 m", 128)]));

        Assert.Equal(["20 m"], actual.AllowedTransmitBands);
        Assert.Equal(128, Assert.Single(actual.TransmitBandPowerLimits!).MaximumRfPowerLevel);
        Assert.Equal(HttpMethod.Put, handler.LastMethod);
        Assert.Equal("/api/v1/settings/hardware/transmit-bands", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal("synthetic-secret-token", handler.LastLeaseToken);
    }

    [Fact]
    public async Task ManualCwSendUsesDedicatedEndpointAndLease()
    {
        RecordingHandler handler = new(
            new SendCwResponse(true, 1, 20, true, DateTimeOffset.UnixEpoch));
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        await client.SendCwAsync(
            "synthetic-secret-token",
            new SendCwRequest(
                "E",
                20,
                14_060_000,
                13,
                AgentProtocol.ManualCwConfirmation));

        Assert.Equal("/api/v1/radio/cw/send", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal("synthetic-secret-token", handler.LastLeaseToken);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
    }

    [Fact]
    public async Task QsoRobotArmAndSendUseSeparateEndpointsAndConfirmations()
    {
        QsoRobotArmStatus armStatus = new(
            CapabilityEnabled: true,
            IsArmed: true,
            DateTimeOffset.UnixEpoch.AddMinutes(1),
            FrequencyHz: 14_060_000,
            RfPowerLevel: 13,
            WordsPerMinute: 20,
            RemainingMessages: 3);
        RecordingHandler armHandler = new(armStatus);
        using HttpClient armHttp = new(armHandler);
        AgentApiClient armClient = new(armHttp);

        await armClient.ArmQsoRobotAsync(
            "synthetic-secret-token",
            new QsoRobotArmRequest(
                AgentProtocol.QsoRobotArmConfirmation,
                14_060_000,
                13,
                20,
                60,
                3));

        Assert.Equal("/api/v1/robot/arm", armHandler.LastRequestUri?.AbsolutePath);
        Assert.Equal("synthetic-secret-token", armHandler.LastLeaseToken);

        RecordingHandler sendHandler = new(
            new SendCwResponse(true, 1, 20, true, DateTimeOffset.UnixEpoch));
        using HttpClient sendHttp = new(sendHandler);
        AgentApiClient sendClient = new(sendHttp);
        await sendClient.SendQsoRobotCwAsync(
            "synthetic-secret-token",
            new SendCwRequest(
                "E",
                20,
                14_060_000,
                13,
                AgentProtocol.QsoRobotCwConfirmation));

        Assert.Equal("/api/v1/robot/cw/send", sendHandler.LastRequestUri?.AbsolutePath);
        Assert.Equal("synthetic-secret-token", sendHandler.LastLeaseToken);
    }

    [Fact]
    public async Task HandoffRequestAndClaimKeepClaimSecretInDedicatedHeader()
    {
        OperatorHandoffSummary summary = new(
            "synthetic-request-id",
            "Synthetic Requester",
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddMinutes(1),
            OperatorHandoffState.Pending);
        RecordingHandler requestHandler = new(
            new OperatorHandoffTicket("synthetic-claim-token", summary));
        using HttpClient requestHttp = new(requestHandler);
        AgentApiClient requestClient = new(requestHttp);

        await requestClient.RequestOperatorHandoffAsync(
            new RequestOperatorHandoffRequest("Synthetic Requester", 120));

        Assert.Equal("/api/v1/operator/handoff", requestHandler.LastRequestUri?.AbsolutePath);
        Assert.Equal(HttpMethod.Post, requestHandler.LastMethod);

        RecordingHandler claimHandler = new(
            new OperatorHandoffClaimResponse(OperatorHandoffState.Pending, Lease: null));
        using HttpClient claimHttp = new(claimHandler);
        AgentApiClient claimClient = new(claimHttp);
        await claimClient.ClaimOperatorHandoffAsync("synthetic-claim-token");

        Assert.Equal("/api/v1/operator/handoff/claim", claimHandler.LastRequestUri?.AbsolutePath);
        Assert.Equal("synthetic-claim-token", claimHandler.LastHandoffClaimToken);
        Assert.Equal(string.Empty, claimHandler.LastRequestUri?.Query);
    }

    [Fact]
    public async Task HandoffApprovalRequiresOwnerLeaseHeader()
    {
        OperatorHandoffSummary summary = new(
            "synthetic-request-id",
            "Synthetic Requester",
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddMinutes(1),
            OperatorHandoffState.Approved);
        RecordingHandler handler = new(summary);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        await client.ApproveOperatorHandoffAsync(
            "synthetic-owner-lease-token",
            new ResolveOperatorHandoffRequest(summary.RequestId));

        Assert.Equal("/api/v1/operator/handoff/approve", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal("synthetic-owner-lease-token", handler.LastLeaseToken);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(AgentProtocol.ReceiveNotReadyErrorCode)]
    public async Task PreservesAgentValidationMessageAndHttpStatus(string? code)
    {
        using HttpClient httpClient = new(
            new ErrorHandler(
                HttpStatusCode.BadRequest,
                "Synthetic validation failure.", code));
        AgentApiClient client = new(httpClient);

        HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.SendCwAsync(
                "synthetic-secret-token",
                new SendCwRequest(
                    "E",
                    20,
                    14_060_000,
                    13,
                    AgentProtocol.ManualCwConfirmation)));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("Synthetic validation failure.", exception.Message);
        Assert.Equal(code, AgentApiClient.GetErrorCode(exception));
    }

    [Fact]
    public async Task ReadsBoundedPrivateLogbookView()
    {
        AgentLogbookResponse expected = new(
            1,
            [new AgentLogbookEntry(DateTimeOffset.UnixEpoch, "XX1TEST", 14.06m, "CW", "599", "579")]);
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        AgentLogbookResponse actual = await client.GetLogbookAsync(limit: 25);

        Assert.Equal(expected.TotalCount, actual.TotalCount);
        Assert.Equal(expected.Entries, actual.Entries);
        Assert.Equal("/api/v1/logbook", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal("?limit=25", handler.LastRequestUri?.Query);
    }

    [Fact]
    public async Task AppendsConfirmedQsoThroughLeaseProtectedEndpoint()
    {
        AgentLogbookEntry expected = new(
            DateTimeOffset.UnixEpoch,
            "XX1TEST",
            14.06m,
            "CW",
            "599",
            "579");
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        AgentLogbookEntry actual = await client.AppendQsoLogAsync(
            "synthetic-secret-token",
            new AppendQsoLogRequest(
                DateTimeOffset.UnixEpoch,
                "XX1TEST",
                14_060_000,
                "599",
                "579"));

        Assert.Equal(expected, actual);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/v1/logbook", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal("synthetic-secret-token", handler.LastLeaseToken);
    }

    [Fact]
    public async Task ReadsDiagnosticMetadataWithoutLocalDirectory()
    {
        AgentDiagnosticsResponse expected = new(
            [new AgentDiagnosticFile("cwcopilot-agent-synthetic.log", 100, DateTimeOffset.UnixEpoch)]);
        RecordingHandler handler = new(expected);
        using HttpClient httpClient = new(handler);
        AgentApiClient client = new(httpClient);

        AgentDiagnosticsResponse actual = await client.GetDiagnosticsAsync(limit: 10);

        Assert.Equal(expected.Files, actual.Files);
        Assert.Equal("/api/v1/diagnostics", handler.LastRequestUri?.AbsolutePath);
        Assert.Equal("?limit=10", handler.LastRequestUri?.Query);
    }

    private static AgentStatusResponse CreateStatus() => new(
        AgentProtocol.Version,
        Revision: 7,
        DateTimeOffset.UnixEpoch,
        AgentRunMode.Manual,
        AgentActivity.Idle,
        new AgentRadioStatus(
            "Synthetic Radio",
            AgentDeviceConnectionState.Disconnected,
            FrequencyHz: null,
            Mode: null,
            IsTransmitting: false,
            TransmitInterlockEnabled: true,
            LastError: null),
        new AgentAudioStatus(
            AgentDeviceConnectionState.Disconnected,
            InputDisplayName: null,
            IsMonitoring: false,
            LastError: null),
        OperatorLease: null);

    private sealed class RecordingHandler(object response) : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions JsonOptions = CreateOptions();

        public Uri? LastRequestUri { get; private set; }

        public string? LastLeaseToken { get; private set; }

        public string? LastAccessToken { get; private set; }

        public string? LastClientInstance { get; private set; }

        public string? LastHandoffClaimToken { get; private set; }

        public HttpMethod? LastMethod { get; private set; }

        public string LastResponseJson { get; private set; } = string.Empty;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            LastMethod = request.Method;
            LastLeaseToken = request.Headers.TryGetValues(
                AgentProtocol.LeaseHeaderName,
                out IEnumerable<string>? values)
                ? values.Single()
                : null;
            LastAccessToken = request.Headers.TryGetValues(
                AgentProtocol.AccessTokenHeaderName,
                out IEnumerable<string>? accessValues)
                ? accessValues.Single()
                : null;
            LastClientInstance = request.Headers.TryGetValues(
                AgentProtocol.ClientInstanceHeaderName,
                out IEnumerable<string>? clientValues)
                ? clientValues.Single()
                : null;
            LastHandoffClaimToken = request.Headers.TryGetValues(
                AgentProtocol.HandoffClaimHeaderName,
                out IEnumerable<string>? claimValues)
                ? claimValues.Single()
                : null;
            string json = JsonSerializer.Serialize(response, response.GetType(), JsonOptions);
            LastResponseJson = json;
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
        }

        private static JsonSerializerOptions CreateOptions()
        {
            JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
            options.Converters.Add(new JsonStringEnumConverter());
            return options;
        }
    }

    private sealed class ErrorHandler(HttpStatusCode statusCode, string message, string? code)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                new HttpResponseMessage(statusCode)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new { Error = message, code }),
                        Encoding.UTF8,
                        "application/json")
                });
    }

    private sealed class EventStreamHandler : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }

        public string? LastAccessToken { get; private set; }

        public string? LastClientInstance { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            LastAccessToken = request.Headers.TryGetValues(
                AgentProtocol.AccessTokenHeaderName,
                out IEnumerable<string>? accessValues)
                ? accessValues.Single()
                : null;
            LastClientInstance = request.Headers.TryGetValues(
                AgentProtocol.ClientInstanceHeaderName,
                out IEnumerable<string>? clientValues)
                ? clientValues.Single()
                : null;
            AgentEvent agentEvent = new(
                17,
                DateTimeOffset.UnixEpoch,
                AgentEventType.AgentStarted,
                "Synthetic event",
                3);
            string json = JsonSerializer.Serialize(agentEvent, CreateOptions());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"data: {json}\n\n", Encoding.UTF8, "text/event-stream")
            });
        }

        private static JsonSerializerOptions CreateOptions()
        {
            JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
            options.Converters.Add(new JsonStringEnumConverter());
            return options;
        }
    }

    private sealed class EmptyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(string.Empty, Encoding.UTF8, "application/json")
            });
    }
}
