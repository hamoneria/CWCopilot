using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.SimulatorHost;

public sealed partial class SimulatorState(
    TimeProvider timeProvider,
    SimulatorEventHub eventHub) : IDisposable
{
    private const string StationId = "synthetic-station";
    private const string RadioModelId = "simulator";
    private readonly object _sync = new();
    private readonly SemaphoreSlim _transmitGate = new(1, 1);
    private readonly Channel<string> _completedTransmissions =
        Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
    private readonly List<AgentLogbookEntry> _logbook = [];
    private readonly Dictionary<string, (string SessionId, DateTimeOffset ExpiresAtUtc)>
        _workedReservations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StationProfile> _stations =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [StationId] = new StationProfile(
                StationId,
                "Synthetic station",
                RadioModelId,
                SyntheticOperator(),
                SyntheticHardware())
        };
    private CancellationTokenSource? _transmitCancellation;
    private CancellationTokenSource? _receiveCancellation;
    private TaskCompletionSource? _receiveCompletion;
    private long _revision = 1;
    private AgentRunMode _runMode = AgentRunMode.Manual;
    private AgentActivity _activity = AgentActivity.Receiving;
    private AgentDeviceConnectionState _radioConnection =
        AgentDeviceConnectionState.Connected;
    private long _frequencyHz = 7_030_000;
    private AgentRadioMode _radioMode = AgentRadioMode.Cw;
    private bool _isTransmitting;
    private AgentDeviceConnectionState _audioConnection =
        AgentDeviceConnectionState.Connected;
    private bool _audioMonitoring = true;
    private Lease? _lease;
    private Handoff? _handoff;
    private QsoRobotArmStatus _arm = Disarmed();
    private AgentOperatorProfile _operator = SyntheticOperator();
    private AgentHardwareSettings _hardware = SyntheticHardware();
    private double _timeScale = 1;
    private SimulationScenarioKind _scenario = SimulationScenarioKind.Manual;
    private string _correspondentCallsign = "XX1TEST";
    private double _scenarioWpm = 18;
    private bool _automaticReplies;
    private bool _paused;
    private int _cqCount;
    private int _scenarioGeneration;
    private int _scenarioStep;
    private long _audioFrameSequence;
    private double _audioSignalEnvelope;
    private bool _virtualRxActive;
    private bool _virtualRxKeyDown;
    private double _virtualRxProgress;
    private double? _virtualRxDurationSeconds;
    private double _virtualRxToneFrequencyHz = 700;
    private double _currentAudioRmsDbfs = -54;
    private double _currentAudioPeakDbfs = -42;
    private EtherSignalPlayback? _etherRxSignal;
    private bool _disposed;

    public event Action<VirtualAgentTransmissionEvent>? VirtualTransmissionChanged;

    public DateTimeOffset StartedAtUtc { get; } = timeProvider.GetUtcNow();

    public ChannelReader<string> CompletedTransmissions =>
        _completedTransmissions.Reader;

    public AgentStatusResponse GetStatus()
    {
        lock (_sync)
        {
            ExpireVolatileStateLocked();
            return CreateStatusLocked();
        }
    }

    public VirtualStationRegistration GetVirtualStationRegistration(string stationId)
    {
        lock (_sync)
        {
            return new VirtualStationRegistration(
                stationId,
                _frequencyHz,
                _radioMode,
                _radioConnection == AgentDeviceConnectionState.Connected &&
                _audioConnection == AgentDeviceConnectionState.Connected &&
                _audioMonitoring &&
                !_isTransmitting);
        }
    }

    public VirtualAgentPersistentState ExportPersistentState()
    {
        lock (_sync)
        {
            return new VirtualAgentPersistentState(
                _operator,
                _hardware,
                _frequencyHz,
                _radioMode,
                _logbook.ToArray());
        }
    }

    public void ImportPersistentState(VirtualAgentPersistentState persistent)
    {
        ArgumentNullException.ThrowIfNull(persistent);
        ValidateCallsign(persistent.Operator.Callsign, "Operator callsign");
        if (persistent.FrequencyHz is < 100_000 or > 3_000_000_000 ||
            !Enum.IsDefined(persistent.Mode))
        {
            throw BadRequest(
                "invalid_persistent_state",
                "Stored virtual radio tuning is invalid.");
        }

        lock (_sync)
        {
            _operator = persistent.Operator;
            _hardware = persistent.Hardware;
            _frequencyHz = persistent.FrequencyHz;
            _radioMode = persistent.Mode;
            _logbook.Clear();
            _logbook.AddRange(persistent.Logbook);
            _stations[StationId] = _stations[StationId] with
            {
                Operator = _operator,
                Hardware = _hardware
            };
            ++_revision;
        }
    }

    public AgentSettingsResponse GetSettings()
    {
        lock (_sync)
        {
            StationProfile station = _stations[StationId];
            return new AgentSettingsResponse(
                _operator,
                _hardware,
                StationId,
                station.Name,
                RadioModelId);
        }
    }

    public AgentStationProfilesResponse GetStations()
    {
        lock (_sync)
        {
            return new AgentStationProfilesResponse(
                StationId,
                _stations.Values
                    .Select(profile => new AgentStationProfileSummary(
                        profile.Id,
                        profile.Name,
                        profile.RadioModelId,
                        "SIMULATION",
                        profile.Id.Equals(StationId, StringComparison.OrdinalIgnoreCase),
                        profile.Operator.Callsign,
                        HardwareConfigured: true))
                    .ToArray());
        }
    }

    public AgentHardwareDiscoveryResponse GetHardwareDiscovery() => new(
        SerialPorts: [],
        AudioInputs:
        [
            new AgentAudioInputOption(
                "synthetic-input",
                "Synthetic audio input",
                IsDefault: true)
        ],
        SavedPortName: null,
        SavedBaudRate: 19_200,
        SavedAudioInputId: "synthetic-input");

    public AgentLogbookResponse GetLogbook(int limit)
    {
        if (limit is < 1 or > 500)
        {
            throw BadRequest("invalid_limit", "Logbook limit must be between 1 and 500.");
        }

        lock (_sync)
        {
            return new AgentLogbookResponse(
                _logbook.Count,
                _logbook
                    .OrderByDescending(static entry => entry.StartedAtUtc)
                    .Take(limit)
                    .ToArray());
        }
    }

    public AgentLogbookEntry AppendQso(
        string leaseToken,
        AppendQsoLogRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateCallsign(request.Callsign, "QSO callsign");
        if (request.FrequencyHz is < 100_000 or > 3_000_000_000)
        {
            throw BadRequest(
                "invalid_frequency",
                "Simulation frequency must be between 100 kHz and 3 GHz.");
        }

        AgentLogbookEntry entry = new(
            request.StartedAtUtc,
            request.Callsign.Trim().ToUpperInvariant(),
            request.FrequencyHz / 1_000_000m,
            AgentRadioMode.Cw.ToString(),
            request.RstSent,
            request.RstReceived);
        long revision;
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            _logbook.Add(entry);
            revision = ++_revision;
        }

        eventHub.Publish(
            AgentEventType.QsoLogged,
            "Synthetic QSO added to the simulation logbook.",
            revision,
            loggedQso: entry);
        return entry;
    }

    public WorkedBeforeResponse CheckWorkedBefore(
        string leaseToken,
        CheckWorkedBeforeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _ = new RadioFrequency(request.FrequencyHz);
        _ = CallsignIdentity.NormalizeBase(request.Callsign);
        WorkedReservationAction action = request.EffectiveReservationAction;
        if (request.WindowHours is < 0 or > 8_760 ||
            (action is WorkedReservationAction.Acquire or WorkedReservationAction.Renew) &&
                (request.ReservationSeconds is < 30 or > 300) ||
            action != WorkedReservationAction.Inspect &&
                string.IsNullOrWhiteSpace(request.SessionId))
        {
            throw BadRequest(
                "invalid_worked_before_request",
                "Worked-before request values are outside the allowed range.");
        }

        if (action != WorkedReservationAction.Inspect)
        {
            lock (_sync)
            {
                RequireLeaseLocked(leaseToken);
            }
        }

        string callsign = CallsignIdentity.NormalizeBase(request.Callsign);
        string band = ResolveBand(request.FrequencyHz);
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset cutoff = now.AddHours(-request.WindowHours);
        lock (_sync)
        {
            foreach (string expiredKey in _workedReservations
                         .Where(pair => pair.Value.ExpiresAtUtc <= now)
                         .Select(static pair => pair.Key)
                         .ToArray())
            {
                _workedReservations.Remove(expiredKey);
            }

            AgentLogbookEntry? same = _logbook
                .Where(entry =>
                    request.WindowHours > 0 &&
                    entry.StartedAtUtc >= cutoff &&
                    CallsignIdentity.NormalizeBase(entry.Callsign) == callsign &&
                    entry.FrequencyMegahertz is decimal mhz &&
                    ResolveBand(mhz) == band)
                .OrderByDescending(static entry => entry.StartedAtUtc)
                .FirstOrDefault();
            AgentLogbookEntry? other = _logbook
                .Where(entry =>
                    request.WindowHours > 0 &&
                    entry.StartedAtUtc >= cutoff &&
                    CallsignIdentity.NormalizeBase(entry.Callsign) == callsign &&
                    entry.FrequencyMegahertz is decimal mhz &&
                    ResolveBand(mhz) != band)
                .OrderByDescending(static entry => entry.StartedAtUtc)
                .FirstOrDefault();
            string key = $"{StationId}|{callsign}|{band}";
            if (action is WorkedReservationAction.Release or WorkedReservationAction.Commit &&
                _workedReservations.TryGetValue(key, out var owned) &&
                string.Equals(owned.SessionId, request.SessionId, StringComparison.Ordinal))
            {
                _workedReservations.Remove(key);
            }
            bool hasReservation = _workedReservations.TryGetValue(key, out var reservation);
            bool reservedByOther = hasReservation &&
                !string.Equals(reservation.SessionId, request.SessionId, StringComparison.Ordinal);
            WorkedBeforeDecision decision = reservedByOther
                ? WorkedBeforeDecision.ReservedByAnotherSession
                : action == WorkedReservationAction.Renew &&
                    (!hasReservation ||
                     !string.Equals(
                         reservation.SessionId,
                         request.SessionId,
                         StringComparison.Ordinal))
                    ? WorkedBeforeDecision.ReservationNotOwned
                : same is not null
                ? WorkedBeforeDecision.WorkedThisBandWithinWindow
                : other is not null
                    ? WorkedBeforeDecision.WorkedOtherBandWithinWindow
                    : WorkedBeforeDecision.NeverWorked;
            bool allowed = decision is WorkedBeforeDecision.NeverWorked or
                WorkedBeforeDecision.WorkedOtherBandWithinWindow;
            bool reserved = false;
            DateTimeOffset? reservationExpiresAtUtc = null;
            if ((action == WorkedReservationAction.Acquire ||
                 action == WorkedReservationAction.Renew &&
                 hasReservation &&
                 string.Equals(
                     reservation.SessionId,
                     request.SessionId,
                     StringComparison.Ordinal)) &&
                allowed)
            {
                reservationExpiresAtUtc = now.AddSeconds(request.ReservationSeconds);
                _workedReservations[key] = (
                    request.SessionId!,
                    reservationExpiresAtUtc.Value);
                reserved = true;
            }

            return new WorkedBeforeResponse(
                decision,
                callsign,
                band,
                allowed,
                same?.StartedAtUtc,
                other?.FrequencyMegahertz is decimal otherMhz
                    ? ResolveBand(otherMhz)
                    : null,
                reserved,
                reservationExpiresAtUtc);
        }
    }

    private static string ResolveBand(long frequencyHz) =>
        IaruRegion1CwBandCatalog.Find(new RadioFrequency(frequencyHz))?.Name ??
        $"frequency:{frequencyHz}";

    private static string ResolveBand(decimal frequencyMegahertz) =>
        ResolveBand(checked((long)Math.Round(
            frequencyMegahertz * 1_000_000m,
            MidpointRounding.AwayFromZero)));

    public AgentOperatorProfile UpdateOperator(
        string leaseToken,
        UpdateOperatorProfileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateCallsign(request.Callsign, "Operator callsign");
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            _operator = new AgentOperatorProfile(
                request.Callsign.Trim().ToUpperInvariant(),
                request.Name,
                request.Qth,
                request.Locator,
                request.Country,
                request.City);
            _stations[StationId] = _stations[StationId] with { Operator = _operator };
            ++_revision;
            return _operator;
        }
    }

    public AgentHardwareSettings UpdateTransmitBands(
        string leaseToken,
        UpdateTransmitBandsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string[] bands = request.BandNames
            .Where(static band => !string.IsNullOrWhiteSpace(band))
            .Select(static band => band.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (bands.Length == 0)
        {
            throw BadRequest(
                "invalid_transmit_bands",
                "At least one synthetic transmit band is required.");
        }

        AgentTransmitBandPowerLimit[] limits =
            request.PowerLimits?.ToArray() ??
            bands.Select(static band =>
                new AgentTransmitBandPowerLimit(
                    band,
                    AgentProtocol.DefaultRfPowerLevel))
                .ToArray();
        if (limits.Any(static limit =>
                limit.MaximumRfPowerLevel is < 1 or > AgentProtocol.MaximumRfPowerLevel))
        {
            throw BadRequest(
                "invalid_power_limit",
                "Synthetic power limits must be between 1 and 255.");
        }

        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            _hardware = _hardware with
            {
                AllowedTransmitBands = bands,
                TransmitBandPowerLimits = limits
            };
            _stations[StationId] = _stations[StationId] with { Hardware = _hardware };
            ++_revision;
            return _hardware;
        }
    }

    public AgentHardwareSettings UpdateHardware(
        string leaseToken,
        UpdateHardwareProfileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            ++_revision;
            return _hardware;
        }
    }

    public AgentStationProfilesResponse ApplyStations(
        string leaseToken,
        ApplyAgentStationProfilesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            if (!request.ActiveProfileId.Equals(StationId, StringComparison.OrdinalIgnoreCase) ||
                request.Profiles.Count != 1 ||
                !request.Profiles[0].Id.Equals(StationId, StringComparison.OrdinalIgnoreCase))
            {
                throw BadRequest(
                    "simulation_station_fixed",
                    "SimulatorHost exposes one fixed synthetic station.");
            }

            StationProfile current = _stations[StationId];
            _stations[StationId] = current with
            {
                Name = NormalizeStationName(request.Profiles[0].Name)
            };
            ++_revision;
            return GetStations();
        }
    }

    public AgentStationProfilesResponse CreateStation(
        string leaseToken,
        CreateAgentStationProfileRequest request)
    {
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            throw BadRequest(
                "simulation_station_fixed",
                "SimulatorHost exposes one fixed synthetic station.");
        }
    }

    public AgentStationProfilesResponse UpdateStation(
        string leaseToken,
        string profileId,
        UpdateAgentStationProfileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            RequireSyntheticStation(profileId);
            _stations[StationId] = _stations[StationId] with
            {
                Name = NormalizeStationName(request.Name),
                RadioModelId = RadioModelId
            };
            ++_revision;
            return GetStations();
        }
    }

    public AgentStationProfilesResponse DeleteStation(
        string leaseToken,
        string profileId)
    {
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            RequireSyntheticStation(profileId);
            throw BadRequest(
                "simulation_station_fixed",
                "The active synthetic station cannot be deleted.");
        }
    }

    public AgentStationProfilesResponse ActivateStation(
        string leaseToken,
        string profileId)
    {
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            RequireSyntheticStation(profileId);
            return GetStations();
        }
    }

    public OperatorLeaseResponse AcquireLease(AcquireOperatorLeaseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string client = NormalizeClientName(request.ClientName);
        int seconds = ValidateLeaseDuration(request.RequestedDurationSeconds);
        OperatorLeaseResponse response;
        long revision;
        lock (_sync)
        {
            ExpireVolatileStateLocked();
            if (_lease is not null)
            {
                throw Conflict(
                    "operator_lease_busy",
                    "Another simulation client currently controls the Agent.");
            }

            _lease = new Lease(
                NewToken(),
                client,
                timeProvider.GetUtcNow().AddSeconds(seconds));
            revision = ++_revision;
            response = new OperatorLeaseResponse(
                _lease.Token,
                _lease.ClientName,
                _lease.ExpiresAtUtc);
        }

        eventHub.Publish(
            AgentEventType.OperatorLeaseAcquired,
            "Simulation control lease acquired.",
            revision);
        return response;
    }

    public OperatorLeaseResponse RenewLease(
        string leaseToken,
        RenewOperatorLeaseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        int seconds = ValidateLeaseDuration(request.RequestedDurationSeconds);
        OperatorLeaseResponse response;
        long revision;
        lock (_sync)
        {
            Lease lease = RequireLeaseLocked(leaseToken);
            _lease = lease with
            {
                ExpiresAtUtc = timeProvider.GetUtcNow().AddSeconds(seconds)
            };
            revision = ++_revision;
            response = new OperatorLeaseResponse(
                _lease.Token,
                _lease.ClientName,
                _lease.ExpiresAtUtc);
        }

        eventHub.Publish(
            AgentEventType.OperatorLeaseRenewed,
            "Simulation control lease renewed.",
            revision);
        return response;
    }

    public void ReleaseLease(string leaseToken)
    {
        long revision;
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            _lease = null;
            _arm = Disarmed();
            _workedReservations.Clear();
            _runMode = AgentRunMode.Manual;
            revision = ++_revision;
        }

        eventHub.Publish(
            AgentEventType.OperatorLeaseReleased,
            "Simulation control lease released.",
            revision);
    }

    public OperatorHandoffSummary? GetHandoff()
    {
        lock (_sync)
        {
            ExpireVolatileStateLocked();
            return _handoff?.Summary;
        }
    }

    public OperatorHandoffTicket RequestHandoff(RequestOperatorHandoffRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string client = NormalizeClientName(request.ClientName);
        int duration = ValidateHandoffDuration(request.RequestedDurationSeconds);
        OperatorHandoffTicket ticket;
        long revision;
        lock (_sync)
        {
            ExpireVolatileStateLocked();
            if (_lease is null)
            {
                throw Conflict(
                    "handoff_not_required",
                    "No simulation controller currently owns the lease.");
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            OperatorHandoffSummary summary = new(
                Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
                client,
                now,
                now.AddSeconds(duration),
                OperatorHandoffState.Pending);
            _handoff = new Handoff(NewToken(), summary);
            revision = ++_revision;
            ticket = new OperatorHandoffTicket(_handoff.ClaimToken, summary);
        }

        eventHub.Publish(
            AgentEventType.OperatorHandoffRequested,
            "Simulation control handoff requested.",
            revision);
        return ticket;
    }

    public OperatorHandoffSummary ResolveHandoff(
        string leaseToken,
        ResolveOperatorHandoffRequest request,
        bool approve)
    {
        ArgumentNullException.ThrowIfNull(request);
        OperatorHandoffSummary summary;
        long revision;
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            ExpireVolatileStateLocked();
            if (_handoff is null ||
                !_handoff.Summary.RequestId.Equals(
                    request.RequestId,
                    StringComparison.Ordinal))
            {
                throw BadRequest(
                    "handoff_not_found",
                    "The simulation handoff request was not found.");
            }

            summary = _handoff.Summary with
            {
                State = approve
                    ? OperatorHandoffState.Approved
                    : OperatorHandoffState.Denied
            };
            _handoff = _handoff with { Summary = summary };
            revision = ++_revision;
        }

        eventHub.Publish(
            AgentEventType.OperatorHandoffResolved,
            approve
                ? "Simulation control handoff approved."
                : "Simulation control handoff denied.",
            revision);
        return summary;
    }

    public OperatorHandoffClaimResponse ClaimHandoff(string claimToken)
    {
        OperatorHandoffClaimResponse response;
        long revision;
        lock (_sync)
        {
            ExpireVolatileStateLocked();
            if (_handoff is null ||
                !_handoff.ClaimToken.Equals(claimToken, StringComparison.Ordinal))
            {
                throw Unauthorized(
                    "invalid_handoff_claim",
                    "The simulation handoff claim token is invalid.");
            }

            if (_handoff.Summary.State != OperatorHandoffState.Approved)
            {
                return new OperatorHandoffClaimResponse(
                    _handoff.Summary.State,
                    Lease: null);
            }

            DateTimeOffset expires = timeProvider.GetUtcNow().AddSeconds(30);
            _lease = new Lease(
                NewToken(),
                _handoff.Summary.RequesterClientName,
                expires);
            response = new OperatorHandoffClaimResponse(
                OperatorHandoffState.Approved,
                new OperatorLeaseResponse(
                    _lease.Token,
                    _lease.ClientName,
                    expires));
            _handoff = null;
            _arm = Disarmed();
            revision = ++_revision;
        }

        eventHub.Publish(
            AgentEventType.OperatorLeaseAcquired,
            "Simulation control lease transferred.",
            revision);
        return response;
    }

    public AgentStatusResponse ConnectRadio(string leaseToken)
    {
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            _radioConnection = AgentDeviceConnectionState.Connected;
            _activity = _audioMonitoring
                ? AgentActivity.Receiving
                : AgentActivity.Idle;
            ++_revision;
            return CreateStatusLocked();
        }
    }

    public AgentStatusResponse RefreshRadio(string leaseToken)
    {
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            return CreateStatusLocked();
        }
    }

    public AgentStatusResponse DisconnectRadio(string leaseToken)
    {
        CancellationTokenSource? transmission;
        CancellationTokenSource? reception;
        AgentStatusResponse status;
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            transmission = _transmitCancellation;
            reception = _receiveCancellation;
            _automaticReplies = false;
            ++_scenarioGeneration;
            _isTransmitting = false;
            _radioConnection = AgentDeviceConnectionState.Disconnected;
            _audioMonitoring = false;
            _etherRxSignal = null;
            _activity = AgentActivity.Idle;
            ++_revision;
            status = CreateStatusLocked();
        }
        transmission?.Cancel();
        reception?.Cancel();
        PublishStatus(
            "Synthetic radio and audio disconnected safely.",
            status.Revision);
        return status;
    }

    public AgentStatusResponse ConfigureReceive(
        string leaseToken,
        ConfigureReceiveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FrequencyHz is < 100_000 or > 3_000_000_000)
        {
            throw BadRequest(
                "invalid_frequency",
                "Simulation frequency must be between 100 kHz and 3 GHz.");
        }

        if (request.SquelchLevel is < 0 or > 255)
        {
            throw BadRequest(
                "invalid_squelch",
                "Simulation squelch must be between 0 and 255.");
        }

        AgentStatusResponse status;
        CancellationTokenSource? reception;
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            EnsureNotTransmittingLocked();
            reception = _receiveCancellation;
            _radioConnection = AgentDeviceConnectionState.Connected;
            _frequencyHz = request.FrequencyHz;
            _radioMode = request.Mode;
            _etherRxSignal = null;
            _activity = _audioMonitoring
                ? AgentActivity.Receiving
                : AgentActivity.Idle;
            ++_revision;
            status = CreateStatusLocked();
        }

        reception?.Cancel();
        PublishStatus("Synthetic receive configuration applied.", status.Revision);
        return status;
    }

    public AgentStatusResponse StartAudio(string leaseToken)
    {
        AgentStatusResponse status;
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            _audioConnection = AgentDeviceConnectionState.Connected;
            _audioMonitoring = true;
            if (!_isTransmitting)
            {
                _activity = AgentActivity.Receiving;
            }
            ++_revision;
            status = CreateStatusLocked();
        }

        PublishStatus("Synthetic audio monitor started.", status.Revision);
        return status;
    }

    public AgentStatusResponse StartReceiveWithoutLease(ConfigureReceiveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FrequencyHz is < 100_000 or > 3_000_000_000)
        {
            throw BadRequest(
                "invalid_frequency",
                "Simulation frequency must be between 100 kHz and 3 GHz.");
        }

        if (request.SquelchLevel is < 0 or > 255)
        {
            throw BadRequest(
                "invalid_squelch",
                "Simulation squelch must be between 0 and 255.");
        }

        AgentStatusResponse status;
        CancellationTokenSource? reception;
        lock (_sync)
        {
            ExpireVolatileStateLocked();
            if (_lease is not null)
            {
                if (_audioMonitoring) return CreateStatusLocked();
                throw Conflict(
                    "operator_has_control",
                    "The station operator currently has control.");
            }

            EnsureNotTransmittingLocked();
            reception = _receiveCancellation;
            _radioConnection = AgentDeviceConnectionState.Connected;
            _frequencyHz = request.FrequencyHz;
            _radioMode = request.Mode;
            _etherRxSignal = null;
            _audioConnection = AgentDeviceConnectionState.Connected;
            _audioMonitoring = true;
            _activity = AgentActivity.Receiving;
            ++_revision;
            status = CreateStatusLocked();
        }

        reception?.Cancel();
        PublishStatus("Synthetic receive started without operator control.", status.Revision);
        return status;
    }

    public AgentStatusResponse StopAudio(string leaseToken)
    {
        AgentStatusResponse status;
        CancellationTokenSource? reception;
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            reception = _receiveCancellation;
            _automaticReplies = false;
            ++_scenarioGeneration;
            _audioMonitoring = false;
            _etherRxSignal = null;
            if (!_isTransmitting)
            {
                _activity = AgentActivity.Idle;
            }
            ++_revision;
            status = CreateStatusLocked();
        }

        reception?.Cancel();
        PublishStatus("Synthetic audio monitor stopped.", status.Revision);
        return status;
    }

    public QsoRobotArmStatus GetArmStatus()
    {
        lock (_sync)
        {
            ExpireVolatileStateLocked();
            return _arm;
        }
    }

    public QsoRobotArmStatus ArmRobot(
        string leaseToken,
        QsoRobotArmRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmation.Equals(
                AgentProtocol.QsoRobotArmConfirmation,
                StringComparison.Ordinal))
        {
            throw BadRequest(
                "robot_confirmation_required",
                "Robot arm confirmation is invalid.");
        }

        if (request.DurationSeconds is < 1 or
            > AgentProtocol.MaximumQsoRobotSessionDurationSeconds ||
            request.MaximumMessages is < 1 or
            > AgentProtocol.MaximumQsoRobotMessagesPerArm)
        {
            throw BadRequest(
                "invalid_robot_arm",
                "Robot arm duration or message limit is invalid.");
        }

        ValidateTransmitParameters(
            request.FrequencyHz,
            request.RfPowerLevel,
            request.WordsPerMinute);
        QsoRobotArmStatus status;
        long revision;
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            _arm = new QsoRobotArmStatus(
                CapabilityEnabled: true,
                IsArmed: true,
                timeProvider.GetUtcNow().AddSeconds(request.DurationSeconds),
                request.FrequencyHz,
                request.RfPowerLevel,
                request.WordsPerMinute,
                request.MaximumMessages);
            _runMode = AgentRunMode.QsoRobot;
            revision = ++_revision;
            status = _arm;
        }

        eventHub.Publish(
            AgentEventType.QsoRobotArmed,
            "Simulation robot transmission armed.",
            revision);
        return status;
    }

    public QsoRobotArmStatus DisarmRobot(string leaseToken)
    {
        long revision;
        lock (_sync)
        {
            RequireLeaseLocked(leaseToken);
            _arm = Disarmed();
            _runMode = AgentRunMode.Manual;
            revision = ++_revision;
        }

        eventHub.Publish(
            AgentEventType.QsoRobotDisarmed,
            "Simulation robot transmission disarmed.",
            revision);
        return GetArmStatus();
    }

    public Task<SendCwResponse> SendManualCwAsync(
        string leaseToken,
        SendCwRequest request,
        CancellationToken cancellationToken) =>
        SendCwCoreAsync(
            leaseToken,
            request,
            isRobot: false,
            cancellationToken);

    public Task<SendCwResponse> SendRobotCwAsync(
        string leaseToken,
        SendCwRequest request,
        CancellationToken cancellationToken) =>
        SendCwCoreAsync(
            leaseToken,
            request,
            isRobot: true,
            cancellationToken);

    public StopResponse Stop()
    {
        CancellationTokenSource? transmitCancellation;
        CancellationTokenSource? receiveCancellation;
        long revision;
        lock (_sync)
        {
            transmitCancellation = _transmitCancellation;
            receiveCancellation = _receiveCancellation;
            _automaticReplies = false;
            ++_scenarioGeneration;
            _isTransmitting = false;
            _arm = Disarmed();
            _workedReservations.Clear();
            _runMode = AgentRunMode.Manual;
            _etherRxSignal = null;
            _activity = _audioMonitoring
                ? AgentActivity.Receiving
                : AgentActivity.Idle;
            revision = ++_revision;
        }
        transmitCancellation?.Cancel();
        receiveCancellation?.Cancel();
        eventHub.Publish(
            AgentEventType.StopRequested,
            "Simulation STOP requested.",
            revision);
        return new StopResponse(
            Accepted: true,
            revision,
            timeProvider.GetUtcNow());
    }

    public Task<AgentEvent> InjectDecodedCwAsync(
        string text,
        double wordsPerMinute,
        double toneFrequencyHz = 700,
        CancellationToken cancellationToken = default) =>
        ReceiveVirtualCwAsync(
            text,
            wordsPerMinute,
            toneFrequencyHz,
            cancellationToken);

    public AgentEvent ReceiveEtherDelivery(VirtualEtherDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        AgentStatusResponse status;
        lock (_sync)
        {
            if (_etherRxSignal is not null &&
                (delivery.TransmissionId is null ||
                 string.Equals(
                     _etherRxSignal.TransmissionId,
                     delivery.TransmissionId,
                     StringComparison.Ordinal)))
            {
                _etherRxSignal = null;
            }
            status = CreateStatusLocked();
            if (_radioConnection != AgentDeviceConnectionState.Connected ||
                !_audioMonitoring ||
                _audioConnection != AgentDeviceConnectionState.Connected ||
                _isTransmitting ||
                _frequencyHz != delivery.FrequencyHz ||
                _radioMode != delivery.Mode)
            {
                return eventHub.Publish(
                    AgentEventType.StatusChanged,
                    "Virtual Ether delivery skipped because the station is not receiving on that channel.",
                    _revision);
            }
        }

        if (delivery.Kind == VirtualEtherDeliveryKind.Collision)
        {
            return eventHub.Publish(
                AgentEventType.Warning,
                "Virtual Ether collision prevented CW decode.",
                status.Revision,
                code: "simulation.ether_collision");
        }

        string normalized = NormalizeCwText(delivery.Text ?? string.Empty);
        return eventHub.Publish(
            AgentEventType.CwDecoded,
            "Virtual Ether CW message decoded.",
            status.Revision,
            new AgentDecodedCwMessage(
                normalized,
                700,
                delivery.WordsPerMinute,
                96,
                delivery.FrequencyHz),
            code: AgentEventCodes.SimulationRxDecoded);
    }

    public void ObserveEtherSignals(IReadOnlyList<VirtualOnAirSignal> signals)
    {
        ArgumentNullException.ThrowIfNull(signals);
        lock (_sync)
        {
            bool canReceive =
                _radioConnection == AgentDeviceConnectionState.Connected &&
                _audioConnection == AgentDeviceConnectionState.Connected &&
                _audioMonitoring &&
                !_isTransmitting &&
                !_virtualRxActive;
            VirtualOnAirSignal? selected = canReceive
                ? signals.FirstOrDefault(signal =>
                    signal.FrequencyHz == _frequencyHz &&
                    signal.Mode == _radioMode)
                : null;
            if (selected is null)
            {
                _etherRxSignal = null;
                return;
            }

            if (_etherRxSignal is not null &&
                string.Equals(
                    _etherRxSignal.TransmissionId,
                    selected.TransmissionId,
                    StringComparison.Ordinal))
            {
                _etherRxSignal = _etherRxSignal with
                {
                    HasCollision = selected.HasCollision
                };
                return;
            }

            int effectiveWpm = Math.Clamp(
                (int)Math.Round(
                    selected.WordsPerMinute,
                    MidpointRounding.AwayFromZero),
                MorseKeyingEncoder.MinimumWordsPerMinute,
                MorseKeyingEncoder.MaximumWordsPerMinute);
            MorseKeyingPlan plan = MorseKeyingEncoder.Encode(
                NormalizeCwText(selected.Text),
                effectiveWpm);
            _etherRxSignal = EtherSignalPlayback.Create(
                selected,
                plan,
                timeProvider.GetUtcNow());
            _activity = AgentActivity.Receiving;
            ++_revision;
        }
    }

    private async Task<AgentEvent> ReceiveVirtualCwAsync(
        string text,
        double wordsPerMinute,
        double toneFrequencyHz,
        CancellationToken cancellationToken)
    {
        string normalized = NormalizeCwText(text);
        if (wordsPerMinute is < MorseKeyingEncoder.MinimumWordsPerMinute or
                > MorseKeyingEncoder.MaximumWordsPerMinute ||
            toneFrequencyHz is < 100 or > 3_000)
        {
            throw BadRequest(
                "invalid_synthetic_cw",
                "Synthetic CW speed or tone frequency is invalid.");
        }

        int effectiveWpm = Math.Clamp(
            (int)Math.Round(wordsPerMinute, MidpointRounding.AwayFromZero),
            MorseKeyingEncoder.MinimumWordsPerMinute,
            MorseKeyingEncoder.MaximumWordsPerMinute);
        MorseKeyingPlan plan = HumanizedCwKeyingPlanner.Create(
            normalized,
            effectiveWpm,
            humanizedTiming: true);
        CancellationTokenSource localCancellation;
        TaskCompletionSource localCompletion;
        double timeScale;
        long startedRevision;
        lock (_sync)
        {
            if (_virtualRxActive || _etherRxSignal is not null)
            {
                throw Conflict(
                    "virtual_rx_active",
                    "Another synthetic signal is already on air.");
            }
            if (_radioConnection != AgentDeviceConnectionState.Connected ||
                !_audioMonitoring ||
                _audioConnection != AgentDeviceConnectionState.Connected)
            {
                throw Conflict(
                    "virtual_rx_unavailable",
                    "Synthetic radio and audio must be connected before virtual RX.");
            }

            localCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            localCompletion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _receiveCancellation = localCancellation;
            _receiveCompletion = localCompletion;
            _virtualRxActive = true;
            _virtualRxKeyDown = false;
            _virtualRxProgress = 0;
            _virtualRxToneFrequencyHz = toneFrequencyHz;
            _activity = AgentActivity.Receiving;
            timeScale = _timeScale;
            _virtualRxDurationSeconds =
                ScaleDuration(plan.TotalDuration, timeScale).TotalSeconds;
            startedRevision = ++_revision;
        }

        AgentEvent lastEvent = eventHub.Publish(
            AgentEventType.StatusChanged,
            "Synthetic CW signal is on air.",
            startedRevision,
            code: AgentEventCodes.SimulationRxStarted);
        TimeSpan elapsed = TimeSpan.Zero;
        bool completed = false;
        try
        {
            foreach (MorseKeyingEvent keyingEvent in plan.Events)
            {
                lock (_sync)
                {
                    _virtualRxKeyDown = keyingEvent.IsKeyDown;
                    _virtualRxProgress = plan.TotalDuration > TimeSpan.Zero
                        ? Math.Clamp(
                            elapsed.TotalSeconds / plan.TotalDuration.TotalSeconds,
                            0,
                            1)
                        : 1;
                }
                await Task.Delay(
                        ScaleDuration(keyingEvent.Duration, timeScale),
                        timeProvider,
                        localCancellation.Token)
                    .ConfigureAwait(false);
                elapsed += keyingEvent.Duration;
            }
            completed = true;
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            // STOP, reset, pause, retune, or disconnect cancelled virtual RX.
        }
        finally
        {
            long finishedRevision;
            lock (_sync)
            {
                if (ReferenceEquals(_receiveCancellation, localCancellation))
                {
                    _receiveCancellation = null;
                    _receiveCompletion = null;
                }
                _virtualRxActive = false;
                _virtualRxKeyDown = false;
                _virtualRxProgress = completed ? 1 : 0;
                _virtualRxDurationSeconds = null;
                _currentAudioRmsDbfs = -54;
                _currentAudioPeakDbfs = -42;
                _activity = _audioMonitoring &&
                    _radioConnection == AgentDeviceConnectionState.Connected
                        ? AgentActivity.Receiving
                        : AgentActivity.Idle;
                finishedRevision = ++_revision;
            }
            localCancellation.Dispose();
            localCompletion.TrySetResult();
            lastEvent = eventHub.Publish(
                AgentEventType.StatusChanged,
                completed
                    ? "Synthetic CW signal completed."
                    : "Synthetic CW signal cancelled.",
                finishedRevision,
                code: completed
                    ? AgentEventCodes.SimulationRxCompleted
                    : AgentEventCodes.SimulationRxCancelled);
        }

        if (!completed)
        {
            return lastEvent;
        }

        AgentStatusResponse status = GetStatus();
        return eventHub.Publish(
            AgentEventType.CwDecoded,
            "Synthetic decoded CW event.",
            status.Revision,
            new AgentDecodedCwMessage(
                normalized,
                toneFrequencyHz,
                wordsPerMinute,
                normalized.Contains('?') ? 48 : 96,
                status.Radio.FrequencyHz),
            code: AgentEventCodes.SimulationRxDecoded);
    }

    public AgentAudioVisualizationFrame PublishAudioVisualization()
    {
        AgentAudioVisualizationFrame frame;
        long revision;
        lock (_sync)
        {
            _audioFrameSequence++;
            DateTimeOffset now = timeProvider.GetUtcNow();
            bool signalActive = _virtualRxActive || _etherRxSignal is not null;
            bool keyDown = _virtualRxActive
                ? _virtualRxKeyDown
                : _etherRxSignal?.IsKeyDown(now) ?? false;
            bool collision = _etherRxSignal?.HasCollision ?? false;
            double toneFrequencyHz = _virtualRxActive
                ? _virtualRxToneFrequencyHz
                : _etherRxSignal?.ToneFrequencyHz ?? 700;
            double targetEnvelope = keyDown ? 1 : 0;
            double envelopeResponse = keyDown ? 0.78 : 0.62;
            _audioSignalEnvelope +=
                (targetEnvelope - _audioSignalEnvelope) * envelopeResponse;
            if (!signalActive && _audioSignalEnvelope < 0.002)
            {
                _audioSignalEnvelope = 0;
            }

            frame = SyntheticAudioVisualization.Create(
                _audioFrameSequence,
                signalActive,
                _audioSignalEnvelope,
                toneFrequencyHz,
                collision);
            _currentAudioRmsDbfs = frame.RmsDbfs;
            _currentAudioPeakDbfs = frame.PeakDbfs;
            revision = _revision;
        }

        eventHub.Publish(
            AgentEventType.AudioVisualizationUpdated,
            "Synthetic audio visualization updated.",
            revision,
            audioVisualization: frame);
        return frame;
    }

    public SimulationStateResponse GetSimulationState()
    {
        lock (_sync)
        {
            return new SimulationStateResponse(
                "SIMULATION",
                HardwareAccessPossible: false,
                _timeScale,
                _scenario,
                _correspondentCallsign,
                _automaticReplies,
                _paused,
                _scenarioStep,
                CreateStatusLocked(),
                _virtualRxActive || _etherRxSignal is not null,
                _etherRxSignal?.Progress(timeProvider.GetUtcNow()) ??
                    _virtualRxProgress,
                _etherRxSignal?.PlannedDuration.TotalSeconds ??
                    _virtualRxDurationSeconds);
        }
    }

    public SimulationStateResponse SetTimeScale(SimulationTimingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.TimeScale is < 0.1 or > 100)
        {
            throw BadRequest(
                "invalid_time_scale",
                "Simulation time scale must be between 0.1 and 100.");
        }

        lock (_sync)
        {
            _timeScale = request.TimeScale;
            return GetSimulationState();
        }
    }

    public async Task<AgentEvent> StartScenarioAsync(
        SimulationScenarioRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateCallsign(request.CorrespondentCallsign, "Correspondent callsign");
        if (request.WordsPerMinute is < MorseKeyingEncoder.MinimumWordsPerMinute or
                > MorseKeyingEncoder.MaximumWordsPerMinute)
        {
            throw BadRequest(
                "invalid_scenario_wpm",
                $"Scenario WPM must be between {MorseKeyingEncoder.MinimumWordsPerMinute} " +
                $"and {MorseKeyingEncoder.MaximumWordsPerMinute}.");
        }

        await CancelVirtualReceiveAsync().ConfigureAwait(false);
        string correspondent;
        string own;
        lock (_sync)
        {
            _scenario = request.Scenario;
            _correspondentCallsign =
                request.CorrespondentCallsign.Trim().ToUpperInvariant();
            _scenarioWpm = request.WordsPerMinute;
            _automaticReplies = request.AutomaticReplies;
            _paused = false;
            _cqCount = 0;
            _scenarioStep = 0;
            ++_scenarioGeneration;
            correspondent = _correspondentCallsign;
            own = _operator.Callsign;
        }
        return request.Scenario switch
        {
            SimulationScenarioKind.ForeignCq =>
                await ReceiveVirtualCwAsync(
                    $"CQ CQ DE {correspondent} {correspondent} K",
                    request.WordsPerMinute,
                    700,
                    cancellationToken).ConfigureAwait(false),
            SimulationScenarioKind.PartialDecode =>
                await ReceiveVirtualCwAsync(
                    "CQ ?Q DE XX1T?ST K",
                    request.WordsPerMinute,
                    700,
                    cancellationToken).ConfigureAwait(false),
            SimulationScenarioKind.MultipleCallers =>
                await ReceiveMultipleCallersAsync(
                    request.WordsPerMinute,
                    cancellationToken).ConfigureAwait(false),
            SimulationScenarioKind.AgentError =>
                PublishScenarioError(),
            SimulationScenarioKind.AiChat =>
                await ReceiveVirtualCwAsync(
                    $"{own} DE {correspondent} WX SUNNY HERE HW CPY BK",
                    request.WordsPerMinute,
                    700,
                    cancellationToken).ConfigureAwait(false),
            _ => eventHub.Publish(
                AgentEventType.StatusChanged,
                $"Synthetic scenario started: {request.Scenario}.",
                GetStatus().Revision)
        };
    }

    public async Task<SimulationStateResponse> StopScenarioAsync()
    {
        lock (_sync)
        {
            _scenario = SimulationScenarioKind.Manual;
            _automaticReplies = false;
            _paused = false;
            _cqCount = 0;
            _scenarioStep = 0;
            ++_scenarioGeneration;
        }
        await CancelVirtualReceiveAsync().ConfigureAwait(false);
        return GetSimulationState();
    }

    public async Task<SimulationStateResponse> PauseScenarioAsync()
    {
        lock (_sync)
        {
            _paused = true;
        }
        await CancelVirtualReceiveAsync().ConfigureAwait(false);
        return GetSimulationState();
    }

    public SimulationStateResponse ResumeScenario()
    {
        lock (_sync)
        {
            _paused = false;
            return GetSimulationState();
        }
    }

    public async Task<AgentEvent> AdvanceScenarioAsync(
        CancellationToken cancellationToken = default)
    {
        string text;
        double wpm;
        int generation;
        int step;
        lock (_sync)
        {
            if (_scenario == SimulationScenarioKind.Manual)
            {
                throw Conflict(
                    "scenario_not_running",
                    "No virtual correspondent scenario is running.");
            }

            text = BuildScenarioMessageLocked();
            wpm = _scenarioWpm;
            generation = _scenarioGeneration;
            step = _scenarioStep;
        }

        AgentEvent result = await ReceiveVirtualCwAsync(
                text,
                wpm,
                700,
                cancellationToken)
            .ConfigureAwait(false);
        if (result.Type == AgentEventType.CwDecoded)
        {
            lock (_sync)
            {
                if (generation == _scenarioGeneration &&
                    step == _scenarioStep)
                {
                    ++_scenarioStep;
                }
            }
            if (text.EndsWith("73 SK", StringComparison.Ordinal))
            {
                AddScenarioQso();
            }
        }
        return result;
    }

    public async Task<SimulationStateResponse> ResetSimulationAsync()
    {
        Stop();
        await CancelVirtualReceiveAsync().ConfigureAwait(false);
        lock (_sync)
        {
            _runMode = AgentRunMode.Manual;
            _activity = AgentActivity.Receiving;
            _radioConnection = AgentDeviceConnectionState.Connected;
            _frequencyHz = 7_030_000;
            _radioMode = AgentRadioMode.Cw;
            _isTransmitting = false;
            _audioConnection = AgentDeviceConnectionState.Connected;
            _audioMonitoring = true;
            _lease = null;
            _handoff = null;
            _arm = Disarmed();
            _operator = SyntheticOperator();
            _hardware = SyntheticHardware();
            _stations[StationId] = new StationProfile(
                StationId,
                "Synthetic station",
                RadioModelId,
                _operator,
                _hardware);
            _logbook.Clear();
            _timeScale = 1;
            _scenario = SimulationScenarioKind.Manual;
            _correspondentCallsign = "XX1TEST";
            _scenarioWpm = 18;
            _automaticReplies = false;
            _paused = false;
            _cqCount = 0;
            _scenarioStep = 0;
            ++_scenarioGeneration;
            ++_revision;
            return GetSimulationState();
        }
    }

    public async Task ProcessAutomaticRepliesAsync(CancellationToken cancellationToken)
    {
        await foreach (string transmittedText in _completedTransmissions
            .Reader.ReadAllAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            double timeScale;
            string? reply;
            int generation;
            lock (_sync)
            {
                timeScale = _timeScale;
                generation = _scenarioGeneration;
                reply = _automaticReplies && !_paused
                    ? GetAutomaticScenarioReplyLocked(transmittedText)
                    : null;
            }
            if (reply is null)
            {
                continue;
            }

            await Task.Delay(
                    TimeSpan.FromMilliseconds(Math.Max(20, 800 / timeScale)),
                    timeProvider,
                cancellationToken)
                .ConfigureAwait(false);
            lock (_sync)
            {
                if (generation != _scenarioGeneration ||
                    !_automaticReplies ||
                    _paused)
                {
                    continue;
                }
            }
            AgentEvent received;
            try
            {
                received = await ReceiveVirtualCwAsync(
                        reply,
                        _scenarioWpm,
                        700,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SimulatorApiException exception)
                when (exception.StatusCode == StatusCodes.Status409Conflict)
            {
                // A manual signal, retune, or disconnect won the simulated channel.
                continue;
            }
            if (received.Type == AgentEventType.CwDecoded)
            {
                lock (_sync)
                {
                    if (generation == _scenarioGeneration)
                    {
                        ++_scenarioStep;
                    }
                }
                if (reply.EndsWith("73 SK", StringComparison.Ordinal))
                {
                    AddScenarioQso();
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _completedTransmissions.Writer.TryComplete();
        _transmitCancellation?.Cancel();
        _transmitCancellation?.Dispose();
        _receiveCancellation?.Cancel();
        _receiveCancellation?.Dispose();
        _transmitGate.Dispose();
    }

    private async Task<SendCwResponse> SendCwCoreAsync(
        string leaseToken,
        SendCwRequest request,
        bool isRobot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string expectedConfirmation = isRobot
            ? AgentProtocol.QsoRobotCwConfirmation
            : AgentProtocol.ManualCwConfirmation;
        if (!request.Confirmation.Equals(expectedConfirmation, StringComparison.Ordinal))
        {
            throw BadRequest(
                "cw_confirmation_required",
                "CW transmission confirmation is invalid.");
        }

        string text = NormalizeCwText(request.Text);
        ValidateTransmitParameters(
            request.FrequencyHz,
            request.RfPowerLevel,
            request.WordsPerMinute);
        MorseKeyingPlan plan = HumanizedCwKeyingPlanner.Create(
            text,
            request.WordsPerMinute,
            request.HumanizedTiming,
            request.TimingSeed);
        if (text.Length > AgentProtocol.MaximumConfirmedCwCharacters ||
            plan.TotalDuration >
            TimeSpan.FromSeconds(AgentProtocol.MaximumConfirmedCwDurationSeconds))
        {
            throw BadRequest(
                "cw_message_too_long",
                "CW transmission exceeds the confirmed simulation limits.");
        }

        await _transmitGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        CancellationTokenSource? localCancellation = null;
        Guid localTransmissionId = Guid.NewGuid();
        double actualDurationSeconds = 0;
        bool completed = false;
        try
        {
            double timeScale;
            long startedRevision;
            lock (_sync)
            {
                RequireLeaseLocked(leaseToken);
                EnsureReadyToTransmitLocked(request.FrequencyHz);
                if (isRobot)
                {
                    ExpireVolatileStateLocked();
                    if (!_arm.IsArmed ||
                        _arm.FrequencyHz != request.FrequencyHz ||
                        _arm.RfPowerLevel != request.RfPowerLevel ||
                        _arm.WordsPerMinute != request.WordsPerMinute ||
                        _arm.RemainingMessages < 1)
                    {
                        throw Conflict(
                            "robot_not_armed",
                            "Robot transmission is outside the active simulation arm.");
                    }
                    _arm = _arm with
                    {
                        RemainingMessages = _arm.RemainingMessages - 1
                    };
                    _runMode = AgentRunMode.QsoRobot;
                }
                else
                {
                    _runMode = AgentRunMode.Manual;
                }

                localCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
                _transmitCancellation = localCancellation;
                _frequencyHz = request.FrequencyHz;
                _radioMode = AgentRadioMode.Cw;
                _isTransmitting = true;
                _activity = AgentActivity.Transmitting;
                timeScale = _timeScale;
                actualDurationSeconds =
                    ScaleDuration(plan.TotalDuration, timeScale).TotalSeconds;
                startedRevision = ++_revision;
            }

            eventHub.Publish(
                AgentEventType.CwTransmitStarted,
                "Synthetic CW transmission started.",
                startedRevision);
            PublishStatus(
                "Synthetic Agent entered transmit state.",
                startedRevision);
            PublishVirtualTransmission(new VirtualAgentTransmissionEvent(
                localTransmissionId,
                Started: true,
                Completed: false,
                text,
                request.WordsPerMinute,
                request.FrequencyHz,
                AgentRadioMode.Cw,
                TimeSpan.FromSeconds(actualDurationSeconds)));

            await Task.Delay(
                    ScaleDuration(plan.TotalDuration, timeScale),
                    timeProvider,
                    localCancellation.Token)
                .ConfigureAwait(false);
            completed = true;

            return new SendCwResponse(
                Accepted: true,
                text.Length,
                request.WordsPerMinute,
                RadioStateRestored: true,
                timeProvider.GetUtcNow());
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return new SendCwResponse(
                Accepted: false,
                text.Length,
                request.WordsPerMinute,
                RadioStateRestored: true,
                timeProvider.GetUtcNow());
        }
        finally
        {
            long restoredRevision;
            lock (_sync)
            {
                _isTransmitting = false;
                _activity = _audioMonitoring
                    ? AgentActivity.Receiving
                    : AgentActivity.Idle;
                if (isRobot && _arm.RemainingMessages == 0)
                {
                    _arm = Disarmed();
                    _runMode = AgentRunMode.Manual;
                }
                if (ReferenceEquals(_transmitCancellation, localCancellation))
                {
                    _transmitCancellation = null;
                }
                restoredRevision = ++_revision;
            }
            localCancellation?.Dispose();
            PublishStatus(
                "Synthetic Agent restored receive state.",
                restoredRevision);
            if (completed)
            {
                _completedTransmissions.Writer.TryWrite(request.Text);
            }
            PublishVirtualTransmission(new VirtualAgentTransmissionEvent(
                localTransmissionId,
                Started: false,
                completed,
                text,
                request.WordsPerMinute,
                request.FrequencyHz,
                AgentRadioMode.Cw,
                TimeSpan.FromSeconds(actualDurationSeconds)));
            _transmitGate.Release();
        }
    }

    private void PublishVirtualTransmission(VirtualAgentTransmissionEvent activity)
    {
        Delegate[] handlers = VirtualTransmissionChanged?
            .GetInvocationList() ?? [];
        foreach (Delegate handler in handlers)
        {
            try
            {
                ((Action<VirtualAgentTransmissionEvent>)handler)(activity);
            }
            catch
            {
                // An unavailable Virtual Ether must never compromise local TX->RX restoration.
            }
        }
    }

    private void AddScenarioQso()
    {
        AgentLogbookEntry entry;
        long revision;
        lock (_sync)
        {
            entry = new AgentLogbookEntry(
                timeProvider.GetUtcNow(),
                _correspondentCallsign,
                _frequencyHz / 1_000_000m,
                AgentRadioMode.Cw.ToString(),
                "599",
                "599");
            _logbook.Add(entry);
            revision = ++_revision;
        }
        eventHub.Publish(
            AgentEventType.QsoLogged,
            "Virtual correspondent QSO added to the simulation logbook.",
            revision,
            loggedQso: entry);
    }

    private async Task<AgentEvent> ReceiveMultipleCallersAsync(
        double wordsPerMinute,
        CancellationToken cancellationToken)
    {
        string own;
        string correspondent;
        lock (_sync)
        {
            own = _operator.Callsign;
            correspondent = _correspondentCallsign;
        }
        await ReceiveVirtualCwAsync(
                $"{own} DE {correspondent} K",
                wordsPerMinute,
                700,
                cancellationToken)
            .ConfigureAwait(false);
        return await ReceiveVirtualCwAsync(
                $"{own} DE XX2TEST K",
                wordsPerMinute,
                760,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task CancelVirtualReceiveAsync()
    {
        CancellationTokenSource? cancellation;
        Task? completion;
        lock (_sync)
        {
            cancellation = _receiveCancellation;
            completion = _receiveCompletion?.Task;
        }
        cancellation?.Cancel();
        if (completion is not null)
        {
            await completion.ConfigureAwait(false);
        }
    }

    private AgentEvent PublishScenarioError() =>
        eventHub.Publish(
            AgentEventType.Error,
            "Synthetic scenario error.",
            GetStatus().Revision);

    private string? GetAutomaticScenarioReplyLocked(string transmittedText)
    {
        bool isCq = transmittedText.Contains(
            "CQ",
            StringComparison.OrdinalIgnoreCase);
        if (isCq)
        {
            ++_cqCount;
        }

        string own = _operator.Callsign;
        string? reply = _scenario switch
        {
            SimulationScenarioKind.ReplyToSecondCq
                when isCq && _cqCount >= 2 && _scenarioStep == 0 =>
                $"{own} DE {_correspondentCallsign} K",
            SimulationScenarioKind.ReplyToSecondCq when _scenarioStep == 1 =>
                $"{own} DE {_correspondentCallsign} R RST 579 NAME TEST QTH TEST BK",
            SimulationScenarioKind.ReplyToSecondCq when _scenarioStep == 2 =>
                $"{own} DE {_correspondentCallsign} R TU 73 SK",
            SimulationScenarioKind.CompleteQso
                when isCq && _scenarioStep == 0 =>
                $"{own} DE {_correspondentCallsign} K",
            SimulationScenarioKind.CompleteQso when _scenarioStep == 1 =>
                $"{own} DE {_correspondentCallsign} R RST 579 NAME TEST QTH TEST BK",
            SimulationScenarioKind.CompleteQso when _scenarioStep == 2 =>
                $"{own} DE {_correspondentCallsign} R TU 73 SK",
            SimulationScenarioKind.ForeignCq when _scenarioStep == 0 =>
                $"{own} DE {_correspondentCallsign} R RST 579 NAME TEST QTH TEST BK",
            SimulationScenarioKind.ForeignCq when _scenarioStep == 1 =>
                $"{own} DE {_correspondentCallsign} R TU 73 SK",
            SimulationScenarioKind.MultipleCallers when _scenarioStep == 0 =>
                $"{own} DE {_correspondentCallsign} R RST 579 NAME TEST QTH TEST BK",
            SimulationScenarioKind.MultipleCallers when _scenarioStep == 1 =>
                $"{own} DE {_correspondentCallsign} R TU 73 SK",
            SimulationScenarioKind.AiChat when _scenarioStep == 0 =>
                $"{own} DE {_correspondentCallsign} WX CLOUDY NOW HW CPY BK",
            SimulationScenarioKind.AiChat when _scenarioStep == 1 =>
                $"{own} DE {_correspondentCallsign} TNX CHAT 73 SK",
            _ => null
        };
        return reply;
    }

    private string BuildScenarioMessageLocked()
    {
        string own = _operator.Callsign;
        return _scenario switch
        {
            SimulationScenarioKind.ReplyToSecondCq => _scenarioStep == 0
                ? $"CQ CQ DE {_correspondentCallsign} {_correspondentCallsign} K"
                : $"{own} DE {_correspondentCallsign} 599 599 K",
            SimulationScenarioKind.NoReply =>
                $"CQ CQ DE {_correspondentCallsign} {_correspondentCallsign} K",
            SimulationScenarioKind.ForeignCq =>
                $"CQ CQ DE XX2TEST XX2TEST K",
            SimulationScenarioKind.CompleteQso => (_scenarioStep % 3) switch
            {
                0 => $"CQ CQ DE {_correspondentCallsign} {_correspondentCallsign} K",
                1 => $"{own} DE {_correspondentCallsign} 599 599 NAME TESTER QTH TESTCITY K",
                _ => $"{own} DE {_correspondentCallsign} R TU 73 SK"
            },
            SimulationScenarioKind.PartialDecode =>
                $"?X0?EST DE {_correspondentCallsign} 5?9 K",
            SimulationScenarioKind.MultipleCallers =>
                $"{own} DE {_correspondentCallsign} K XX2TEST XX3TEST",
            SimulationScenarioKind.Timeout =>
                $"{own} DE {_correspondentCallsign} KN",
            SimulationScenarioKind.AgentError =>
                throw Conflict(
                    "scenario_agent_error",
                    "The selected scenario intentionally reports an Agent error."),
            SimulationScenarioKind.AiChat => (_scenarioStep % 3) switch
            {
                0 => $"{own} DE {_correspondentCallsign} GM HW CPY K",
                1 => $"{own} DE {_correspondentCallsign} TNX CALL TEST MESSAGE K",
                _ => $"{own} DE {_correspondentCallsign} TU 73 SK"
            },
            _ => throw Conflict(
                "scenario_not_running",
                "No virtual correspondent scenario is running.")
        };
    }

    private static void ValidateTransmitParameters(
        long frequencyHz,
        int rfPowerLevel,
        int wordsPerMinute)
    {
        if (frequencyHz is < 100_000 or > 3_000_000_000 ||
            rfPowerLevel is < 1 or > AgentProtocol.MaximumRfPowerLevel ||
            wordsPerMinute is < AgentProtocol.MinimumCwWordsPerMinute or
                > AgentProtocol.MaximumCwWordsPerMinute)
        {
            throw BadRequest(
                "invalid_transmit_parameters",
                "Synthetic CW frequency, power, or speed is outside protocol limits.");
        }
    }

    private void EnsureReadyToTransmitLocked(long frequencyHz)
    {
        if (_radioConnection != AgentDeviceConnectionState.Connected ||
            _isTransmitting)
        {
            throw Conflict(
                "radio_not_ready",
                "Synthetic radio is not ready to transmit.");
        }
        if (_frequencyHz != frequencyHz)
        {
            throw Conflict(
                "frequency_not_configured",
                "Configure synthetic receive on the requested frequency first.");
        }
    }

    private void EnsureNotTransmittingLocked()
    {
        if (_isTransmitting)
        {
            throw Conflict(
                "transmission_active",
                "Stop the synthetic transmission before changing radio state.");
        }
    }

    private AgentStatusResponse CreateStatusLocked() => new(
        AgentProtocol.Version,
        _revision,
        timeProvider.GetUtcNow(),
        _runMode,
        _activity,
        new AgentRadioStatus(
            "SIMULATION",
            _radioConnection,
            _frequencyHz,
            _radioMode.ToString(),
            _isTransmitting,
            TransmitInterlockEnabled: true,
            LastError: null),
        new AgentAudioStatus(
            _audioConnection,
            "Synthetic audio input",
            _audioMonitoring,
            LastError: null,
            SignalRmsDbfs: _currentAudioRmsDbfs,
            SignalPeakDbfs: _currentAudioPeakDbfs),
        _lease is null
            ? null
            : new OperatorLeaseSummary(
                _lease.ClientName,
                _lease.ExpiresAtUtc));

    private Lease RequireLeaseLocked(string token)
    {
        ExpireVolatileStateLocked();
        if (_lease is null ||
            string.IsNullOrWhiteSpace(token) ||
            !_lease.Token.Equals(token, StringComparison.Ordinal))
        {
            throw Unauthorized(
                "invalid_operator_lease",
                "A valid simulation operator lease is required.");
        }
        return _lease;
    }

    private void ExpireVolatileStateLocked()
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (_lease is not null && _lease.ExpiresAtUtc <= now)
        {
            _lease = null;
            _arm = Disarmed();
            _runMode = AgentRunMode.Manual;
            ++_revision;
        }
        if (_arm.IsArmed && _arm.ExpiresAtUtc <= now)
        {
            _arm = Disarmed();
            _runMode = AgentRunMode.Manual;
            ++_revision;
        }
        if (_handoff is not null &&
            _handoff.Summary.ExpiresAtUtc <= now &&
            _handoff.Summary.State == OperatorHandoffState.Pending)
        {
            _handoff = _handoff with
            {
                Summary = _handoff.Summary with
                {
                    State = OperatorHandoffState.Expired
                }
            };
            ++_revision;
        }
    }

    private static void RequireSyntheticStation(string profileId)
    {
        if (!profileId.Equals(StationId, StringComparison.OrdinalIgnoreCase))
        {
            throw BadRequest(
                "station_not_found",
                "Synthetic station profile was not found.");
        }
    }

    private static string NormalizeStationName(string value)
    {
        string normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 1 or > 80)
        {
            throw BadRequest(
                "invalid_station_name",
                "Synthetic station name must contain between 1 and 80 characters.");
        }
        return normalized;
    }

    private static string NormalizeClientName(string value)
    {
        string normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 1 or > 80)
        {
            throw BadRequest(
                "invalid_client_name",
                "Client name must contain between 1 and 80 characters.");
        }
        return normalized;
    }

    private static string NormalizeCwText(string value)
    {
        string normalized = value?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalized.Length is < 1 or > 600)
        {
            throw BadRequest(
                "invalid_cw_text",
                "Synthetic CW text must contain between 1 and 600 characters.");
        }
        return normalized;
    }

    private static void ValidateCallsign(string value, string field)
    {
        string normalized = value?.Trim() ?? string.Empty;
        if (!CallsignRegex().IsMatch(normalized))
        {
            throw BadRequest(
                "invalid_callsign",
                $"{field} must be an uppercase callsign containing only A-Z, 0-9 and '/'.");
        }
    }

    private static int ValidateLeaseDuration(int value) =>
        value is >= 5 and <= 300
            ? value
            : throw BadRequest(
                "invalid_lease_duration",
                "Lease duration must be between 5 and 300 seconds.");

    private static int ValidateHandoffDuration(int value) =>
        value is >= 15 and <= 600
            ? value
            : throw BadRequest(
                "invalid_handoff_duration",
                "Handoff duration must be between 15 and 600 seconds.");

    private static TimeSpan ScaleDuration(TimeSpan duration, double timeScale) =>
        TimeSpan.FromTicks(Math.Max(1, (long)(duration.Ticks / timeScale)));

    private static string NewToken() =>
        Convert.ToHexString(Guid.NewGuid().ToByteArray()).ToLowerInvariant();

    private static QsoRobotArmStatus Disarmed() => new(
        CapabilityEnabled: true,
        IsArmed: false,
        ExpiresAtUtc: null,
        FrequencyHz: null,
        RfPowerLevel: null,
        WordsPerMinute: null,
        RemainingMessages: 0);

    private static AgentOperatorProfile SyntheticOperator() => new(
        "XX0TEST",
        "Synthetic Operator",
        "Test QTH",
        "AA00aa",
        "Testland",
        "Test City");

    private static AgentHardwareSettings SyntheticHardware() => new(
        "SIMULATION",
        PortName: null,
        BaudRate: 19_200,
        "Synthetic audio input",
        HasSavedAudioInput: true,
        ["40 m"],
        [new AgentTransmitBandPowerLimit(
            "40 m",
            AgentProtocol.DefaultRfPowerLevel)],
        SupportsHumanizedCwTiming: true);

    private void PublishStatus(string message, long revision) =>
        eventHub.Publish(
            AgentEventType.StatusChanged,
            message,
            revision);

    private static SimulatorApiException BadRequest(string code, string message) =>
        new(StatusCodes.Status400BadRequest, code, message);

    private static SimulatorApiException Unauthorized(string code, string message) =>
        new(StatusCodes.Status401Unauthorized, code, message);

    private static SimulatorApiException Conflict(string code, string message) =>
        new(StatusCodes.Status409Conflict, code, message);

    [GeneratedRegex(
        @"^(?=.{3,16}$)(?=.*[A-Z])(?=.*[0-9])[A-Z0-9]+(?:/[A-Z0-9]+)*$",
        RegexOptions.CultureInvariant)]
    private static partial Regex CallsignRegex();

    private sealed record Lease(
        string Token,
        string ClientName,
        DateTimeOffset ExpiresAtUtc);

    private sealed record Handoff(
        string ClaimToken,
        OperatorHandoffSummary Summary);

    private sealed record EtherSignalPlayback(
        string TransmissionId,
        DateTimeOffset ObservedAtUtc,
        TimeSpan PlannedDuration,
        double ToneFrequencyHz,
        bool HasCollision,
        IReadOnlyList<MorseKeyingEvent> Events,
        double[] EventEndsSeconds,
        double SourceDurationSeconds)
    {
        public static EtherSignalPlayback Create(
            VirtualOnAirSignal signal,
            MorseKeyingPlan plan,
            DateTimeOffset observedAtUtc)
        {
            double elapsed = 0;
            double[] ends = new double[plan.Events.Count];
            for (int index = 0; index < plan.Events.Count; index++)
            {
                elapsed += plan.Events[index].Duration.TotalSeconds;
                ends[index] = elapsed;
            }

            return new EtherSignalPlayback(
                signal.TransmissionId,
                observedAtUtc - TimeSpan.FromSeconds(
                    Math.Clamp(
                        signal.ElapsedSeconds,
                        0,
                        signal.PlannedDurationSeconds)),
                TimeSpan.FromSeconds(signal.PlannedDurationSeconds),
                700,
                signal.HasCollision,
                plan.Events,
                ends,
                Math.Max(elapsed, double.Epsilon));
        }

        public double Progress(DateTimeOffset now) => Math.Clamp(
            (now - ObservedAtUtc).TotalSeconds /
                Math.Max(PlannedDuration.TotalSeconds, double.Epsilon),
            0,
            1);

        public bool IsKeyDown(DateTimeOffset now)
        {
            double progress = Progress(now);
            if (progress >= 1 || Events.Count == 0)
            {
                return false;
            }

            double sourceSeconds = progress * SourceDurationSeconds;
            int index = Array.BinarySearch(EventEndsSeconds, sourceSeconds);
            if (index < 0)
            {
                index = ~index;
            }
            return index < Events.Count && Events[index].IsKeyDown;
        }
    }

    private sealed record StationProfile(
        string Id,
        string Name,
        string RadioModelId,
        AgentOperatorProfile Operator,
        AgentHardwareSettings Hardware);
}
