using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

/// <summary>
/// In-process virtual Agent. It deliberately has no hardware or network dependency and can
/// never energize PTT. Desktop robot code uses it through the normal IAgentApiClient contract.
/// </summary>
public sealed class SimulatedAgentApiClient(TimeProvider? timeProvider = null) :
    IAgentApiClient,
    ISimulationControlClient,
    IAsyncDisposable
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly DateTimeOffset _startedAtUtc = (timeProvider ?? TimeProvider.System).GetUtcNow();
    private readonly List<Channel<AgentEvent>> _eventSubscribers = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _sync = new();
    private readonly List<AgentLogbookEntry> _logbook = [];
    private AgentRunMode _runMode = AgentRunMode.Manual;
    private AgentActivity _activity = AgentActivity.Idle;
    private AgentRadioStatus _radio = new(
        "Virtual CW radio",
        AgentDeviceConnectionState.Connected,
        14_050_000,
        AgentRadioMode.Cw.ToString(),
        false,
        true,
        null);
    private AgentAudioStatus _audio = new(
        AgentDeviceConnectionState.Connected,
        "Synthetic audio loopback",
        false,
        null);
    private OperatorLeaseSummary? _lease;
    private string? _leaseToken;
    private QsoRobotArmStatus _robotArm = new(
        true,
        false,
        null,
        null,
        null,
        null,
        0);
    private CancellationTokenSource _operationCancellation = new();
    private long _revision = 1;
    private long _sequence;
    private int _cqCount;
    private int _scenarioStep;
    private SimulationScenarioKind _scenario = SimulationScenarioKind.Manual;
    private double _speed = 1;
    private bool _paused;

    public SimulationScenarioKind Scenario => _scenario;

    public bool IsPaused => _paused;

    public Task<AgentHealthResponse> GetHealthAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new AgentHealthResponse(
            AgentProtocol.Version,
            "simulation-1.0",
            "SIMULATION",
            _startedAtUtc,
            _timeProvider.GetUtcNow(),
            Capabilities: [AgentCapability.Simulation]));

    public Task<AgentStatusResponse> GetStatusAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Snapshot());

    public Task<AgentSettingsResponse> GetSettingsAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new AgentSettingsResponse(
            new AgentOperatorProfile(
                "XX0TEST",
                "Synthetic Operator",
                "Test QTH",
                "AA00aa",
                "Test Country",
                "Test City"),
            new AgentHardwareSettings(
                "Virtual CW radio",
                "SIM",
                19_200,
                "Synthetic audio loopback",
                true,
                ["20 m"],
                [new AgentTransmitBandPowerLimit("20 m", 13)]),
            "simulation",
            "Safe simulator",
            "virtual-cw"));

    public Task<AgentStationProfilesResponse> GetStationProfilesAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new AgentStationProfilesResponse(
            "simulation",
            [new AgentStationProfileSummary(
                "simulation",
                "Safe simulator",
                "virtual-cw",
                "Virtual CW radio",
                true,
                "XX0TEST",
                true)]));

    public Task<AgentHardwareDiscoveryResponse> GetHardwareDiscoveryAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new AgentHardwareDiscoveryResponse(
            ["SIM"],
            [new AgentAudioInputOption("sim-audio", "Synthetic audio loopback", true)],
            "SIM",
            19_200,
            "sim-audio"));

    public Task<AgentLogbookResponse> GetLogbookAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            AgentLogbookEntry[] entries = _logbook
                .TakeLast(Math.Max(0, limit))
                .Reverse()
                .ToArray();
            return Task.FromResult(new AgentLogbookResponse(_logbook.Count, entries));
        }
    }

    public Task<AgentLogbookEntry> AppendQsoLogAsync(
        string leaseToken,
        AppendQsoLogRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        AgentLogbookEntry entry = new(
            request.StartedAtUtc,
            request.Callsign,
            request.FrequencyHz / 1_000_000m,
            AgentRadioMode.Cw.ToString(),
            request.RstSent,
            request.RstReceived);
        lock (_sync)
        {
            _logbook.Add(entry);
        }
        Publish(
            AgentEventType.QsoLogged,
            AgentEventCodes.For(AgentEventType.QsoLogged),
            loggedQso: entry);
        return Task.FromResult(entry);
    }

    public Task<AgentDiagnosticsResponse> GetDiagnosticsAsync(
        int limit = 20,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new AgentDiagnosticsResponse([]));

    public Task<AgentOperatorProfile> UpdateOperatorProfileAsync(
        string leaseToken,
        UpdateOperatorProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        return Task.FromResult(new AgentOperatorProfile(
            request.Callsign,
            request.Name,
            request.Qth,
            request.Locator,
            request.Country,
            request.City));
    }

    public Task<AgentHardwareSettings> UpdateTransmitBandsAsync(
        string leaseToken,
        UpdateTransmitBandsRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        return GetSettingsAsync(cancellationToken).ContinueWith(
            static task => task.Result.Hardware,
            cancellationToken,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public Task<AgentHardwareSettings> UpdateHardwareProfileAsync(
        string leaseToken,
        UpdateHardwareProfileRequest request,
        CancellationToken cancellationToken = default) =>
        UpdateTransmitBandsAsync(
            leaseToken,
            new UpdateTransmitBandsRequest([], []),
            cancellationToken);

    public Task<StopResponse> StopAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource previousOperations;
        lock (_sync)
        {
            previousOperations = _operationCancellation;
            _operationCancellation = new CancellationTokenSource();
            _runMode = AgentRunMode.Manual;
            _activity = AgentActivity.Idle;
            _radio = _radio with { IsTransmitting = false };
            _audio = _audio with { IsMonitoring = false };
            _robotArm = DisarmedStatus();
            _revision++;
        }
        previousOperations.Cancel();
        previousOperations.Dispose();
        Publish(AgentEventType.StopRequested, "SIM_STOP_CONFIRMED");
        return Task.FromResult(new StopResponse(true, _revision, _timeProvider.GetUtcNow()));
    }

    public Task<QsoRobotArmStatus> GetQsoRobotArmStatusAsync(
        CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            ExpireState();
            return Task.FromResult(_robotArm);
        }
    }

    public Task<QsoRobotArmStatus> ArmQsoRobotAsync(
        string leaseToken,
        QsoRobotArmRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        if (!string.Equals(
                request.Confirmation,
                AgentProtocol.QsoRobotArmConfirmation,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Synthetic robot arm requires the normal explicit confirmation.");
        }
        if (request.DurationSeconds is < 10 or >
            AgentProtocol.MaximumQsoRobotArmDurationSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(request));
        }
        if (request.MaximumMessages is < 1 or >
            AgentProtocol.MaximumQsoRobotMessagesPerArm)
        {
            throw new ArgumentOutOfRangeException(nameof(request));
        }
        lock (_sync)
        {
            DateTimeOffset expiresAt = _timeProvider.GetUtcNow()
                .AddSeconds(request.DurationSeconds);
            if (_lease is null || expiresAt > _lease.ExpiresAtUtc)
            {
                throw new InvalidOperationException(
                    "Synthetic robot arm cannot outlive the operator lease.");
            }
            _runMode = AgentRunMode.QsoRobot;
            _robotArm = new QsoRobotArmStatus(
                true,
                true,
                expiresAt,
                request.FrequencyHz,
                request.RfPowerLevel,
                request.WordsPerMinute,
                request.MaximumMessages);
            _revision++;
        }
        Publish(AgentEventType.QsoRobotArmed, "SIM_ROBOT_ARMED");
        return Task.FromResult(_robotArm);
    }

    public Task<QsoRobotArmStatus> DisarmQsoRobotAsync(
        string leaseToken,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        lock (_sync)
        {
            _robotArm = DisarmedStatus();
            _runMode = AgentRunMode.Manual;
            _revision++;
        }
        Publish(AgentEventType.QsoRobotDisarmed, "SIM_ROBOT_DISARMED");
        return Task.FromResult(_robotArm);
    }

    public Task<OperatorLeaseResponse> AcquireLeaseAsync(
        AcquireOperatorLeaseRequest request,
        CancellationToken cancellationToken = default)
    {
        string token = $"sim-{Guid.NewGuid():N}";
        DateTimeOffset expires = _timeProvider.GetUtcNow()
            .AddSeconds(request.RequestedDurationSeconds);
        lock (_sync)
        {
            ExpireState();
            if (_lease is not null)
            {
                throw new InvalidOperationException(
                    "The synthetic Agent already has an active operator lease.");
            }
            _leaseToken = token;
            _lease = new OperatorLeaseSummary(request.ClientName, expires);
            _revision++;
        }
        Publish(AgentEventType.OperatorLeaseAcquired, "SIM_LEASE_ACQUIRED");
        return Task.FromResult(new OperatorLeaseResponse(token, request.ClientName, expires));
    }

    public Task<OperatorLeaseResponse> RenewLeaseAsync(
        string leaseToken,
        RenewOperatorLeaseRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        DateTimeOffset expires = _timeProvider.GetUtcNow()
            .AddSeconds(request.RequestedDurationSeconds);
        lock (_sync)
        {
            _lease = new OperatorLeaseSummary(_lease?.ClientName ?? "Simulation Desktop", expires);
            _revision++;
        }
        return Task.FromResult(new OperatorLeaseResponse(
            leaseToken,
            _lease.ClientName,
            expires));
    }

    public Task ReleaseLeaseAsync(
        string leaseToken,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        lock (_sync)
        {
            _lease = null;
            _leaseToken = null;
            _robotArm = DisarmedStatus();
            _runMode = AgentRunMode.Manual;
            _revision++;
        }
        Publish(AgentEventType.OperatorLeaseReleased, "SIM_LEASE_RELEASED");
        return Task.CompletedTask;
    }

    public Task<AgentStatusResponse> ConnectRadioAsync(
        string leaseToken,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        return Task.FromResult(Snapshot());
    }

    public Task<AgentStatusResponse> RefreshRadioAsync(
        string leaseToken,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        return Task.FromResult(Snapshot());
    }

    public Task<AgentStatusResponse> ConfigureReceiveAsync(
        string leaseToken,
        ConfigureReceiveRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        lock (_sync)
        {
            _radio = _radio with
            {
                FrequencyHz = request.FrequencyHz,
                Mode = request.Mode.ToString()
            };
            _revision++;
        }
        Publish(AgentEventType.StatusChanged, "SIM_RX_CONFIGURED");
        return Task.FromResult(Snapshot());
    }

    public Task<AgentStatusResponse> StartReceiveAsync(
        ConfigureReceiveRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            _radio = _radio with
            {
                ConnectionState = AgentDeviceConnectionState.Connected,
                FrequencyHz = request.FrequencyHz,
                Mode = request.Mode.ToString()
            };
            _audio = _audio with
            {
                ConnectionState = AgentDeviceConnectionState.Connected,
                IsMonitoring = true
            };
            _activity = AgentActivity.Receiving;
            _revision++;
        }
        Publish(AgentEventType.StatusChanged, "SIM_RECEIVE_STARTED");
        return Task.FromResult(Snapshot());
    }

    public Task<SendCwResponse> SendCwAsync(
        string leaseToken,
        SendCwRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        if (!string.Equals(
                request.Confirmation,
                AgentProtocol.ManualCwConfirmation,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Synthetic manual TX requires the normal explicit confirmation.");
        }
        return SendVirtualAsync(request, cancellationToken);
    }

    public Task<SendCwResponse> SendQsoRobotCwAsync(
        string leaseToken,
        SendCwRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        lock (_sync)
        {
            ExpireState();
            if (!_robotArm.IsArmed ||
                !string.Equals(
                    request.Confirmation,
                    AgentProtocol.QsoRobotCwConfirmation,
                    StringComparison.Ordinal) ||
                request.FrequencyHz != _robotArm.FrequencyHz ||
                request.RfPowerLevel > _robotArm.RfPowerLevel ||
                request.WordsPerMinute != _robotArm.WordsPerMinute ||
                _robotArm.RemainingMessages <= 0)
            {
                throw new UnauthorizedAccessException(
                    "Synthetic robot TX is not covered by an active arm.");
            }
            int remaining = _robotArm.RemainingMessages - 1;
            _robotArm = remaining == 0
                ? DisarmedStatus()
                : _robotArm with { RemainingMessages = remaining };
        }
        return SendVirtualAsync(request, cancellationToken);
    }

    public Task<AgentStatusResponse> DisconnectRadioAsync(
        string leaseToken,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        return Task.FromResult(Snapshot());
    }

    public Task<AgentStatusResponse> StartAudioMonitorAsync(
        string leaseToken,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        lock (_sync)
        {
            _audio = _audio with { IsMonitoring = true };
            _activity = AgentActivity.Receiving;
            _revision++;
        }
        Publish(AgentEventType.StatusChanged, "SIM_AUDIO_STARTED");
        return Task.FromResult(Snapshot());
    }

    public Task<AgentStatusResponse> StopAudioMonitorAsync(
        string leaseToken,
        CancellationToken cancellationToken = default)
    {
        ValidateLease(leaseToken);
        lock (_sync)
        {
            _audio = _audio with { IsMonitoring = false };
            _activity = AgentActivity.Idle;
            _revision++;
        }
        Publish(AgentEventType.StatusChanged, "SIM_AUDIO_STOPPED");
        return Task.FromResult(Snapshot());
    }

    public async IAsyncEnumerable<AgentEvent> WatchEventsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Channel<AgentEvent> subscription = Channel.CreateUnbounded<AgentEvent>(
            new UnboundedChannelOptions { SingleWriter = false, SingleReader = true });
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_lifetime.IsCancellationRequested, this);
            _eventSubscribers.Add(subscription);
        }
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        try
        {
            while (await subscription.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false))
            {
                while (subscription.Reader.TryRead(out AgentEvent? item))
                {
                    yield return item;
                }
            }
        }
        finally
        {
            lock (_sync)
            {
                _eventSubscribers.Remove(subscription);
            }
            subscription.Writer.TryComplete();
        }
    }

    public Task StartScenarioAsync(
        SimulationScenarioKind scenario,
        double speed = 1,
        CancellationToken cancellationToken = default)
    {
        if (speed is < 0.1 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(speed));
        }
        _scenario = scenario;
        _speed = speed;
        _cqCount = 0;
        _scenarioStep = 0;
        _paused = false;
        Publish(AgentEventType.StatusChanged, $"SIM_SCENARIO_STARTED:{scenario}");
        return scenario switch
        {
            SimulationScenarioKind.ForeignCq => InjectDecodedCwAsync(
                "CQ CQ DE XX1TEST XX1TEST K",
                18,
                cancellationToken),
            SimulationScenarioKind.PartialDecode => InjectDecodedCwAsync(
                "CQ ?Q DE XX1T?ST K",
                17,
                cancellationToken),
            SimulationScenarioKind.MultipleCallers => InjectSequenceAsync(
                ["XX0TEST DE XX1TEST K", "XX0TEST DE XX2TEST K"],
                cancellationToken),
            SimulationScenarioKind.AgentError => InjectErrorAsync(),
            SimulationScenarioKind.AiChat => InjectDecodedCwAsync(
                "XX0TEST DE XX1TEST WX SUNNY HERE HW CPY BK",
                16,
                cancellationToken),
            _ => Task.CompletedTask
        };
    }

    public void PauseScenario() => _paused = true;

    public void ResumeScenario() => _paused = false;

    public async Task ResetScenarioAsync(CancellationToken cancellationToken = default)
    {
        await StopAsync(cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            _scenario = SimulationScenarioKind.Manual;
            _speed = 1;
            _cqCount = 0;
            _scenarioStep = 0;
            _paused = false;
        }
        Publish(AgentEventType.StatusChanged, "SIM_SCENARIO_RESET");
    }

    public Task StepScenarioAsync(CancellationToken cancellationToken = default) =>
        InjectDecodedCwCoreAsync(
            _scenario == SimulationScenarioKind.NoReply
                ? "..."
                : "XX0TEST DE XX1TEST R RST 579 NAME TEST QTH TEST BK",
            18,
            force: true,
            cancellationToken);

    public Task InjectDecodedCwAsync(
        string text,
        double wordsPerMinute = 18,
        CancellationToken cancellationToken = default) =>
        InjectDecodedCwCoreAsync(text, wordsPerMinute, force: false, cancellationToken);

    private Task InjectDecodedCwCoreAsync(
        string text,
        double wordsPerMinute,
        bool force,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text) || text.Length > 600)
        {
            throw new ArgumentException("Synthetic CW text must contain 1 to 600 characters.");
        }
        if (_paused && !force)
        {
            return Task.CompletedTask;
        }
        AgentDecodedCwMessage decoded = new(
            text.Trim().ToUpperInvariant(),
            700,
            wordsPerMinute,
            12,
            _radio.FrequencyHz);
        Publish(AgentEventType.CwDecoded, "SIM_CW_DECODED", decoded);
        return Task.CompletedTask;
    }

    private async Task<SendCwResponse> SendVirtualAsync(
        SendCwRequest request,
        CancellationToken cancellationToken)
    {
        CancellationToken operationToken;
        lock (_sync)
        {
            operationToken = _operationCancellation.Token;
        }
        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetime.Token,
                operationToken);
        lock (_sync)
        {
            _radio = _radio with
            {
                FrequencyHz = request.FrequencyHz,
                IsTransmitting = true
            };
            _activity = AgentActivity.Transmitting;
            _revision++;
        }
        Publish(AgentEventType.CwTransmitStarted, "SIM_VIRTUAL_TX_STARTED");
        try
        {
            await Task.Delay(
                    TimeSpan.FromMilliseconds(Math.Max(20, 200 / _speed)),
                    _timeProvider,
                    linked.Token)
                .ConfigureAwait(false);
            lock (_sync)
            {
                _radio = _radio with { IsTransmitting = false };
                _activity = _audio.IsMonitoring ? AgentActivity.Receiving : AgentActivity.Idle;
                _revision++;
            }
            Publish(AgentEventType.StatusChanged, "SIM_VIRTUAL_TX_COMPLETED");
            string? scenarioReply = GetScenarioReply(request.Text);
            if (scenarioReply is not null)
            {
                _ = PublishScenarioReplyAsync(scenarioReply, operationToken);
            }
            return new SendCwResponse(
                true,
                request.Text.Length,
                request.WordsPerMinute,
                true,
                _timeProvider.GetUtcNow());
        }
        finally
        {
            lock (_sync)
            {
                _radio = _radio with { IsTransmitting = false };
                if (_activity == AgentActivity.Transmitting)
                {
                    _activity = _audio.IsMonitoring
                        ? AgentActivity.Receiving
                        : AgentActivity.Idle;
                    _revision++;
                }
            }
        }
    }

    private async Task PublishScenarioReplyAsync(
        string reply,
        CancellationToken operationToken)
    {
        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(
                _lifetime.Token,
                operationToken);
        try
        {
            // The production robot ignores decoder output during the 750 ms
            // post-TX guard. A synthetic correspondent must therefore answer
            // after that guard, just like an over-the-air station would.
            await Task.Delay(
                    TimeSpan.FromMilliseconds(Math.Max(800, 400 / _speed)),
                    _timeProvider,
                    linked.Token)
                .ConfigureAwait(false);
            await InjectDecodedCwAsync(reply, 18, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // STOP/reset/dispose cancels delayed synthetic replies.
        }
    }

    private string? GetScenarioReply(string transmittedText)
    {
        bool isCq = transmittedText.Contains("CQ", StringComparison.OrdinalIgnoreCase);
        if (isCq)
        {
            _cqCount++;
        }
        if (_paused)
        {
            return null;
        }

        return _scenario switch
        {
            SimulationScenarioKind.ReplyToSecondCq when isCq && _cqCount >= 2 =>
                AdvanceScenario("XX0TEST DE XX1TEST K"),
            SimulationScenarioKind.ReplyToSecondCq when _scenarioStep == 1 =>
                AdvanceScenario("XX0TEST DE XX1TEST R RST 579 NAME TEST QTH TEST BK"),
            SimulationScenarioKind.ReplyToSecondCq when _scenarioStep == 2 =>
                AdvanceScenario("XX0TEST DE XX1TEST R TU 73 SK"),
            SimulationScenarioKind.CompleteQso when isCq && _scenarioStep == 0 =>
                AdvanceScenario("XX0TEST DE XX1TEST K"),
            SimulationScenarioKind.CompleteQso when _scenarioStep == 1 =>
                AdvanceScenario("XX0TEST DE XX1TEST R RST 579 NAME TEST QTH TEST BK"),
            SimulationScenarioKind.CompleteQso when _scenarioStep == 2 =>
                AdvanceScenario("XX0TEST DE XX1TEST R TU 73 SK"),
            SimulationScenarioKind.ForeignCq when _scenarioStep == 0 =>
                AdvanceScenario("XX0TEST DE XX1TEST R RST 579 NAME TEST QTH TEST BK"),
            SimulationScenarioKind.ForeignCq when _scenarioStep == 1 =>
                AdvanceScenario("XX0TEST DE XX1TEST R TU 73 SK"),
            SimulationScenarioKind.MultipleCallers when _scenarioStep == 0 =>
                AdvanceScenario("XX0TEST DE XX1TEST R RST 579 NAME TEST QTH TEST BK"),
            SimulationScenarioKind.MultipleCallers when _scenarioStep == 1 =>
                AdvanceScenario("XX0TEST DE XX1TEST R TU 73 SK"),
            SimulationScenarioKind.AiChat when _scenarioStep == 0 =>
                AdvanceScenario("XX0TEST DE XX1TEST WX CLOUDY NOW HW CPY BK"),
            SimulationScenarioKind.AiChat when _scenarioStep == 1 =>
                AdvanceScenario("XX0TEST DE XX1TEST TNX CHAT 73 SK"),
            _ => null
        };
    }

    private string AdvanceScenario(string reply)
    {
        _scenarioStep++;
        return reply;
    }

    private async Task InjectSequenceAsync(
        IReadOnlyList<string> messages,
        CancellationToken cancellationToken)
    {
        foreach (string message in messages)
        {
            await InjectDecodedCwAsync(message, 18, cancellationToken).ConfigureAwait(false);
            await Task.Delay(
                    TimeSpan.FromMilliseconds(Math.Max(20, 250 / _speed)),
                    _timeProvider,
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private Task InjectErrorAsync()
    {
        Publish(AgentEventType.Error, "SIM_AGENT_FAILURE");
        return Task.CompletedTask;
    }

    private AgentStatusResponse Snapshot()
    {
        lock (_sync)
        {
            ExpireState();
            return new AgentStatusResponse(
                AgentProtocol.Version,
                _revision,
                _timeProvider.GetUtcNow(),
                _runMode,
                _activity,
                _radio,
                _audio,
                _lease);
        }
    }

    private void ValidateLease(string leaseToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        lock (_sync)
        {
            ExpireState();
            if (_lease is null ||
                !string.Equals(_leaseToken, leaseToken, StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException(
                    "The synthetic operator lease is missing, expired or belongs to another client.");
            }
        }
    }

    private void ExpireState()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (_lease?.ExpiresAtUtc <= now)
        {
            _lease = null;
            _leaseToken = null;
            _robotArm = DisarmedStatus();
            _runMode = AgentRunMode.Manual;
        }
        else if (_robotArm.ExpiresAtUtc <= now)
        {
            _robotArm = DisarmedStatus();
            _runMode = AgentRunMode.Manual;
        }
    }

    private static QsoRobotArmStatus DisarmedStatus() => new(
        true,
        false,
        null,
        null,
        null,
        null,
        0);

    private void Publish(
        AgentEventType type,
        string code,
        AgentDecodedCwMessage? decoded = null,
        AgentLogbookEntry? loggedQso = null)
    {
        long sequence = Interlocked.Increment(ref _sequence);
        AgentEvent agentEvent = new(
            sequence,
            _timeProvider.GetUtcNow(),
            type,
            code,
            _revision,
            decoded,
            Code: code,
            LoggedQso: loggedQso);
        Channel<AgentEvent>[] subscribers;
        lock (_sync)
        {
            subscribers = _eventSubscribers.ToArray();
        }
        foreach (Channel<AgentEvent> subscriber in subscribers)
        {
            subscriber.Writer.TryWrite(agentEvent);
        }
    }

    Task<SimulationControlState> ISimulationControlClient.GetStateAsync(
        CancellationToken cancellationToken) =>
        Task.FromResult(CreateControlState());

    async Task<AgentEvent> ISimulationControlClient.InjectAsync(
        SimulationInjectRequest request,
        CancellationToken cancellationToken)
    {
        await InjectDecodedCwAsync(
                request.Text,
                request.WordsPerMinute,
                cancellationToken)
            .ConfigureAwait(false);
        return CreateControlEvent(
            AgentEventType.CwDecoded,
            "simulation.rx",
            new AgentDecodedCwMessage(
                request.Text.Trim().ToUpperInvariant(),
                request.ToneFrequencyHz,
                request.WordsPerMinute,
                12,
                _radio.FrequencyHz));
    }

    async Task<AgentEvent> ISimulationControlClient.StartScenarioAsync(
        SimulationStartRequest request,
        CancellationToken cancellationToken)
    {
        await StartScenarioAsync(
                request.Scenario,
                _speed,
                cancellationToken)
            .ConfigureAwait(false);
        return CreateControlEvent(
            AgentEventType.StatusChanged,
            $"simulation.scenario_started:{request.Scenario}");
    }

    Task<SimulationControlState> ISimulationControlClient.PauseAsync(
        CancellationToken cancellationToken)
    {
        PauseScenario();
        return Task.FromResult(CreateControlState());
    }

    Task<SimulationControlState> ISimulationControlClient.ResumeAsync(
        CancellationToken cancellationToken)
    {
        ResumeScenario();
        return Task.FromResult(CreateControlState());
    }

    async Task<AgentEvent> ISimulationControlClient.StepAsync(
        CancellationToken cancellationToken)
    {
        await StepScenarioAsync(cancellationToken).ConfigureAwait(false);
        return CreateControlEvent(
            AgentEventType.CwDecoded,
            "simulation.step");
    }

    async Task<SimulationControlState> ISimulationControlClient.StopAsync(
        CancellationToken cancellationToken)
    {
        await StopAsync(cancellationToken).ConfigureAwait(false);
        _scenario = SimulationScenarioKind.Manual;
        _scenarioStep = 0;
        _paused = false;
        return CreateControlState();
    }

    async Task<SimulationControlState> ISimulationControlClient.ResetAsync(
        CancellationToken cancellationToken)
    {
        await ResetScenarioAsync(cancellationToken).ConfigureAwait(false);
        return CreateControlState();
    }

    Task<SimulationControlState> ISimulationControlClient.SetTimeScaleAsync(
        double timeScale,
        CancellationToken cancellationToken)
    {
        if (timeScale is < 0.1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(timeScale));
        }
        _speed = timeScale;
        return Task.FromResult(CreateControlState());
    }

    private SimulationControlState CreateControlState() => new(
        "SIMULATION",
        HardwareAccessPossible: false,
        _speed,
        _scenario,
        "XX1TEST",
        AutomaticReplies: _scenario is not
            (SimulationScenarioKind.Manual or
             SimulationScenarioKind.NoReply or
             SimulationScenarioKind.Timeout),
        _paused,
        _scenarioStep,
        Snapshot());

    private AgentEvent CreateControlEvent(
        AgentEventType type,
        string code,
        AgentDecodedCwMessage? decoded = null) => new(
        Interlocked.Increment(ref _sequence),
        _timeProvider.GetUtcNow(),
        type,
        code,
        _revision,
        decoded,
        Code: code);

    public ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        lock (_sync)
        {
            _operationCancellation.Cancel();
            _operationCancellation.Dispose();
            foreach (Channel<AgentEvent> subscriber in _eventSubscribers)
            {
                subscriber.Writer.TryComplete();
            }
            _eventSubscribers.Clear();
        }
        _lifetime.Dispose();
        return ValueTask.CompletedTask;
    }
}
