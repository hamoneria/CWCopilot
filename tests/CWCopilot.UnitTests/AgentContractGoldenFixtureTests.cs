using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class AgentContractGoldenFixtureTests
{
    private const string UpdateEnvironmentVariable =
        "CWCOPILOT_UPDATE_CONTRACT_FIXTURES";

    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();

    [Fact]
    public void CheckedInAgentV1FixturesMatchCurrentContracts()
    {
        string fixtureDirectory = Path.Combine(
            FindRepositoryRoot(),
            "contracts",
            "fixtures",
            "agent-v1");
        Dictionary<string, JsonNode> expected = CreateFixtures();

        if (string.Equals(
                Environment.GetEnvironmentVariable(UpdateEnvironmentVariable),
                "1",
                StringComparison.Ordinal))
        {
            Directory.CreateDirectory(fixtureDirectory);
            foreach ((string fileName, JsonNode document) in expected)
            {
                File.WriteAllText(
                    Path.Combine(fixtureDirectory, fileName),
                    document.ToJsonString(SerializerOptions) + Environment.NewLine);
            }
        }

        Assert.True(
            Directory.Exists(fixtureDirectory),
            $"Contract fixtures are missing. Set {UpdateEnvironmentVariable}=1 to generate them.");

        string[] actualFiles = Directory.GetFiles(fixtureDirectory, "*.json")
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray()!;
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), actualFiles);

        foreach ((string fileName, JsonNode expectedDocument) in expected)
        {
            string path = Path.Combine(fixtureDirectory, fileName);
            Assert.True(File.Exists(path), $"Missing contract fixture: {fileName}");
            JsonNode? actualDocument = JsonNode.Parse(File.ReadAllText(path));
            Assert.True(
                JsonNode.DeepEquals(expectedDocument, actualDocument),
                $"Contract fixture is stale: {fileName}. " +
                $"Set {UpdateEnvironmentVariable}=1 to regenerate it.");
        }
    }

    private static Dictionary<string, JsonNode> CreateFixtures()
    {
        DateTimeOffset started = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        DateTimeOffset now = started.AddMinutes(2);
        DateTimeOffset expires = now.AddMinutes(3);
        OperatorLeaseSummary lease = new("Android synthetic client", expires);
        AgentRadioStatus offlineRadio = new(
            "SIMULATOR",
            AgentDeviceConnectionState.Disconnected,
            null,
            null,
            IsTransmitting: false,
            TransmitInterlockEnabled: true,
            LastError: null);
        AgentAudioStatus offlineAudio = new(
            AgentDeviceConnectionState.Disconnected,
            null,
            IsMonitoring: false,
            LastError: null);
        AgentRadioStatus rxRadio = new(
            "SIMULATOR",
            AgentDeviceConnectionState.Connected,
            7_030_000,
            "Cw",
            IsTransmitting: false,
            TransmitInterlockEnabled: true,
            LastError: null);
        AgentAudioStatus rxAudio = new(
            AgentDeviceConnectionState.Connected,
            "Synthetic audio input",
            IsMonitoring: true,
            LastError: null,
            SignalRmsDbfs: -31.5,
            SignalPeakDbfs: -12.25);
        AgentLogbookEntry loggedQso = new(
            started,
            "XX1TEST",
            7.03m,
            "CW",
            "599",
            "579");

        Dictionary<string, JsonNode> fixtures = new(StringComparer.Ordinal)
        {
            ["health-viewer.json"] = Serialize(
                new AgentHealthResponse(
                    AgentProtocol.Version,
                    "1.2.3",
                    "Healthy",
                    started,
                    now,
                    "Viewer")),
            ["status-offline.json"] = Serialize(
                new AgentStatusResponse(
                    AgentProtocol.Version,
                    10,
                    now,
                    AgentRunMode.Manual,
                    AgentActivity.Idle,
                    offlineRadio,
                    offlineAudio,
                    null)),
            ["status-rx.json"] = Serialize(
                new AgentStatusResponse(
                    AgentProtocol.Version,
                    11,
                    now,
                    AgentRunMode.Manual,
                    AgentActivity.Receiving,
                    rxRadio,
                    rxAudio,
                    lease)),
            ["status-tx.json"] = Serialize(
                new AgentStatusResponse(
                    AgentProtocol.Version,
                    12,
                    now,
                    AgentRunMode.Manual,
                    AgentActivity.Transmitting,
                    rxRadio with { IsTransmitting = true },
                    rxAudio with { IsMonitoring = false },
                    lease)),
            ["status-radio-error.json"] = Serialize(
                new AgentStatusResponse(
                    AgentProtocol.Version,
                    13,
                    now,
                    AgentRunMode.Manual,
                    AgentActivity.Faulted,
                    rxRadio with
                    {
                        ConnectionState = AgentDeviceConnectionState.Faulted,
                        LastError = "Synthetic radio fault."
                    },
                    offlineAudio,
                    lease)),
            ["status-audio-error.json"] = Serialize(
                new AgentStatusResponse(
                    AgentProtocol.Version,
                    14,
                    now,
                    AgentRunMode.Manual,
                    AgentActivity.Faulted,
                    rxRadio,
                    rxAudio with
                    {
                        ConnectionState = AgentDeviceConnectionState.Faulted,
                        IsMonitoring = false,
                        LastError = "Synthetic audio fault."
                    },
                    lease)),
            ["lease-response.json"] = Serialize(
                new OperatorLeaseResponse(
                    "synthetic-lease-token",
                    lease.ClientName,
                    lease.ExpiresAtUtc)),
            ["handoff-pending.json"] = Serialize(
                CreateHandoff(started, expires, OperatorHandoffState.Pending)),
            ["handoff-approved.json"] = Serialize(
                CreateHandoff(started, expires, OperatorHandoffState.Approved)),
            ["handoff-denied.json"] = Serialize(
                CreateHandoff(started, expires, OperatorHandoffState.Denied)),
            ["handoff-expired.json"] = Serialize(
                CreateHandoff(started, expires, OperatorHandoffState.Expired)),
            ["event-cw-decoded.json"] = Serialize(
                new AgentEvent(
                    21,
                    now,
                    AgentEventType.CwDecoded,
                    "Synthetic CW decoded.",
                    11,
                    new AgentDecodedCwMessage(
                        "CQ CQ DE XX1TEST",
                        700,
                        18,
                        14.5,
                        7_030_000),
                    Code: AgentEventCodes.For(AgentEventType.CwDecoded))),
            ["event-audio-visualization.json"] = Serialize(
                new AgentEvent(
                    22,
                    now,
                    AgentEventType.AudioVisualizationUpdated,
                    "Synthetic audio frame.",
                    11,
                    AudioVisualization: new AgentAudioVisualizationFrame(
                        -31.5,
                        -12.25,
                        300,
                        1_200,
                        [-80, -54.5, -20.25, -61]),
                    Code: AgentEventCodes.For(AgentEventType.AudioVisualizationUpdated))),
            ["event-qso-logged.json"] = Serialize(
                new AgentEvent(
                    23,
                    now,
                    AgentEventType.QsoLogged,
                    "Synthetic QSO logged.",
                    15,
                    Code: AgentEventCodes.For(AgentEventType.QsoLogged),
                    LoggedQso: loggedQso)),
            ["settings.json"] = Serialize(
                new AgentSettingsResponse(
                    new AgentOperatorProfile(
                        "XX0TEST",
                        "Synthetic Operator",
                        "Test QTH",
                        "AA00aa",
                        "Testland",
                        "Test City"),
                    new AgentHardwareSettings(
                        "SIMULATOR",
                        null,
                        19_200,
                        "Synthetic audio input",
                        HasSavedAudioInput: true,
                        ["40m"],
                        [new AgentTransmitBandPowerLimit("40m", 13)],
                        SupportsHumanizedCwTiming: true),
                    "synthetic-station",
                    "Synthetic station",
                    "simulator")),
            ["stations.json"] = Serialize(
                new AgentStationProfilesResponse(
                    "synthetic-station",
                    [
                        new AgentStationProfileSummary(
                            "synthetic-station",
                            "Synthetic station",
                            "simulator",
                            "SIMULATOR",
                            IsActive: true,
                            "XX0TEST",
                            HardwareConfigured: true)
                    ])),
            ["hardware-discovery.json"] = Serialize(
                new AgentHardwareDiscoveryResponse(
                    ["COM999"],
                    [new AgentAudioInputOption("synthetic-input", "Synthetic audio input", true)],
                    "COM999",
                    19_200,
                    "synthetic-input")),
            ["logbook.json"] = Serialize(new AgentLogbookResponse(1, [loggedQso])),
            ["robot-arm.json"] = Serialize(
                new QsoRobotArmStatus(
                    CapabilityEnabled: true,
                    IsArmed: true,
                    expires,
                    7_030_000,
                    13,
                    18,
                    RemainingMessages: 2)),
            ["error-400.json"] = Serialize(new { Error = "synthetic_bad_request" }),
            ["error-401.json"] = Serialize(new { Error = "Agent authentication failed." }),
            ["error-403.json"] = Serialize(
                new { Error = "Agent credential does not allow this operation." }),
            ["error-409-lease.json"] = Serialize(
                new { Error = "operator_lease_unavailable", CurrentLease = lease }),
            ["error-409-takeover.json"] = Serialize(
                new
                {
                    Error = "radio_not_safe_for_takeover",
                    Message = "Synthetic safe-state confirmation is required."
                }),
            ["error-503.json"] = Serialize(new { Error = "synthetic_hardware_unavailable" }),
            ["error-504.json"] = Serialize(new { Error = "synthetic_restore_timeout" })
        };

        JsonObject unknownStatus = Serialize(
            new AgentStatusResponse(
                AgentProtocol.Version,
                99,
                now,
                AgentRunMode.Manual,
                AgentActivity.Idle,
                offlineRadio,
                offlineAudio,
                null)).AsObject();
        unknownStatus["activity"] = "FutureActivity";
        unknownStatus["futureField"] = new JsonObject { ["value"] = 42 };
        fixtures["status-unknown-enum-extra-field.json"] = unknownStatus;

        JsonObject unknownEvent = Serialize(
            new AgentEvent(
                24,
                now,
                AgentEventType.Warning,
                "Synthetic future event.",
                99,
                Code: "future.event")).AsObject();
        unknownEvent["type"] = "FutureEvent";
        unknownEvent["futurePayload"] = new JsonObject { ["enabled"] = true };
        fixtures["event-unknown-extra-field.json"] = unknownEvent;

        fixtures["station-session.json"] = Serialize(new StationSessionSnapshot(
            "synthetic-station", 42, AgentRunMode.SemiAutomatic, StationSessionRunState.Idle,
            "AwaitingExchangeConfirmation", "ready_to_send", "XX1TEST",
            "XX1TEST DE XX0TEST R UR RST 599 599 BK", "579", "599", started, now.AddSeconds(25), false,
            [new(1, started, true, "XX0TEST DE XX1TEST RST 579 BK", true, 14_060_000)],
            [new(true, "XX0TEST DE XX1TEST TU 73 SK"), new(false, "XX1TEST DE XX0TEST TU 73 SK")],
            ServerTimeUtc: now,
            Automation: new(14_060_000, WordsPerMinute: 20),
            Decisions: [new(1, now, "synthetic_decision", "Synthetic decision.", "XX1TEST")],
            AiRequestsUsed: 2, AiRequestsRemaining: 18, AiConversationStyle: "chat"));
        return fixtures;
    }

    private static OperatorHandoffSummary CreateHandoff(
        DateTimeOffset requestedAtUtc,
        DateTimeOffset expiresAtUtc,
        OperatorHandoffState state) =>
        new(
            "synthetic-request",
            "Android synthetic client",
            requestedAtUtc,
            expiresAtUtc,
            state);

    private static JsonNode Serialize<T>(T value) =>
        JsonSerializer.SerializeToNode(value, SerializerOptions)
        ?? throw new InvalidOperationException("Contract serialization returned null.");

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "CWCopilot.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("CWCopilot repository root was not found.");
    }
}
