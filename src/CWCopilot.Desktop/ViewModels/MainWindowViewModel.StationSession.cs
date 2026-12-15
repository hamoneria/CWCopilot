using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Input;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Domain.Qso;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private StationSessionSnapshot? _stationSession;
    private bool _supportsStationSession;
    private bool _supportsStationAiSettings;
    private bool _supportsAiConversationPolicy;
    private long _aiReadinessRequest;
    private bool _stationSessionAvailable;
    private DateTimeOffset? _stationServerStartedAtUtc;
    private long _stationServerGeneration;
    private bool _applyingStationSession;
    private bool _serverDraftDirty;
    private string _serverDraftBaseline = string.Empty;
    private long _serverDraftRevision;
    private CancellationTokenSource? _serverDraftSaveDelay;
    private readonly SemaphoreSlim _stationSessionMutation = new(1, 1);
    private DateTimeOffset? _observedServerTxStartedAtUtc;
    private string? _observedServerTxText;
    private long? _observedServerTxSequence;

    public bool SupportsStationSession => _supportsStationSession;
    private int AiSessionMessageLimit => SupportsStationSession && _supportsAiConversationPolicy ?
        AgentProtocol.MaximumAutomaticTransmissionsPerSession : AgentProtocol.MaximumStandardQsoRobotMessagesPerArm;
    public string AiMessageLimitLabel => UiText.Format("AiReplyLimitLabel", AiSessionMessageLimit);
    public bool CanShowAutomationPolicy => IsAgentOnline && _stationSessionAvailable;
    public bool HasAiRequestCount => CanShowAutomationPolicy &&
        _stationSession is { Mode: AgentRunMode.AiRobot, AiRequestsRemaining: not null };
    public string AiRequestCount => HasAiRequestCount ? UiText.Format("AiRequestCount", _stationSession!.AiRequestsUsed,
        _stationSession.AiRequestsRemaining) : string.Empty;
    internal StationSessionSnapshot? StationPolicySnapshot => _stationSession;

    internal async Task OpenTrainingReceptionAsync(bool firstUse)
    {
        if (!IsTrainingStation || _readOnlyObserver || !IsAgentOnline || IsListening || IsStationTransmitting ||
            HasRadioSafetyFault || _observedLease is not null || (SupportsStationSession && !_stationSessionAvailable) ||
            _stationSession is { RunState: not StationSessionRunState.Idle } or { RemoteCallsign: not null }
                or { DraftText.Length: > 0 } or { History.Count: > 0 }) return;
        if (firstUse)
        {
            SelectedBand = AvailableBands.FirstOrDefault(band => band.Name == "20 m");
            FrequencyText = "14060000";
        }
        await StartListeningAsync().ConfigureAwait(true);
    }
    internal bool CanEditAutomationPolicy => !_readOnlyObserver && _operatorCredentialAllowed &&
        IsAgentOnline && _stationSessionAvailable && !ServerAutomationActive && (HasControl || _observedLease is null);
    internal StationAutomationSettings CurrentPolicySettings => _stationSession?.Automation ?? new(
        long.TryParse(FrequencyText, NumberStyles.None, CultureInfo.InvariantCulture, out long hz) &&
            hz is >= 100_000 and <= 1_000_000_000 ? hz : 14_060_000);

    internal async Task SaveAutomationPolicyAsync(string stationId, StationAutomationSettings baseline,
        StationAutomationPolicyEditor editor)
    {
        if (!CanEditAutomationPolicy) throw new InvalidOperationException(UiText.Get("AutomationReadOnly"));
        await _stationSessionMutation.WaitAsync(_lifetimeToken).ConfigureAwait(true);
        try
        {
            IAgentStationSessionClient client = (IAgentStationSessionClient)_agent;
            StationSessionSnapshot fresh = await client.GetStationSessionAsync(_lifetimeToken).ConfigureAwait(true);
            StationAutomationSettings current = fresh.Automation ?? CurrentPolicySettings;
            if (fresh.StationProfileId != stationId || !StationAutomationPolicyEditor.SamePolicy(baseline, current))
                throw new InvalidOperationException(UiText.Get("AutomationChanged"));
            StationAutomationSettings edited = editor.Apply(current);
            if (fresh.RunState is StationSessionRunState.Starting or StationSessionRunState.Running or StationSessionRunState.Pausing)
                throw new InvalidOperationException(UiText.Get("AutomationReadOnly"));
            if (!HasControl) await EnsureStationSessionControlAsync(allowPause: false).ConfigureAwait(true);
            if (!HasControl || _controlLeaseToken is null)
                throw new InvalidOperationException(UiText.Get("ServerSessionOtherOperator"));
            ApplyStationSession(await client.UpdateStationSessionAsync(_controlLeaseToken,
                new(fresh.Revision, fresh.Mode, Automation: edited), _lifetimeToken).ConfigureAwait(true));
        }
        finally { _stationSessionMutation.Release(); }
    }
    public ICommand RecoverStationSessionCommand { get; }
    public bool HasStationSessionIssue => SupportsStationSession && IsAgentOnline &&
        (!_stationSessionAvailable || _stationSession?.RunState == StationSessionRunState.Faulted);
    public bool IsSessionRecoveryAvailable => SupportsStationSession && IsAgentOnline && _stationSessionAvailable &&
        _stationSession?.ErrorCode is "session_file_invalid" or "session_save_failed" or "session_event_overflow";
    public string SessionRecoveryNotice => !_stationSessionAvailable ? UiText.Get("ServerSessionUnavailable") :
        _stationSession is { RunState: StationSessionRunState.Faulted } fault ? DescribeStationSession(fault) :
        UiText.Get("ServerSessionFaulted");

    private void NotifyStationSessionAvailability()
    {
        OnPropertyChanged(nameof(CanShowAutomationPolicy));
        OnPropertyChanged(nameof(HasAiRequestCount));
        OnPropertyChanged(nameof(AiRequestCount));
        OnPropertyChanged(nameof(HasStationSessionIssue));
        OnPropertyChanged(nameof(IsSessionRecoveryAvailable));
        OnPropertyChanged(nameof(SessionRecoveryNotice));
        ((AsyncRelayCommand)RecoverStationSessionCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)RestoreSavedSessionDraftCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)DiscardSavedSessionDraftCommand).RaiseCanExecuteChanged();
    }

    private bool ServerAutomationActive => _stationSession is
    {
        RunState: StationSessionRunState.Starting or StationSessionRunState.Running or
            StationSessionRunState.Pausing
    };

    private bool CanPauseServerSession => SupportsStationSession && ServerAutomationActive &&
        IsAgentOnline && _stationSessionAvailable && !_readOnlyObserver && _operatorCredentialAllowed;

    private void DetectStationSession(AgentHealthResponse health)
    {
        if (_stationServerStartedAtUtc is { } previousStart && previousStart != health.StartedAtUtc)
        {
            // Ревизия относится к одному запуску сервера. Повреждённый файл после
            // перезапуска может дать меньшую ревизию, которую всё равно надо показать.
            _stationServerGeneration++;
            _lastStatusRevision = -1;
            ClearStationTuning();
            _stationSession = null;
            _stationSessionAvailable = false;
            _serverDraftSaveDelay?.Cancel();
            _controlLeaseToken = null;
            _controlLeaseGeneration++;
            HasControl = false;
            _observedServerTxStartedAtUtc = null;
            _observedServerTxText = null;
            if (IsTransmitLiveActive)
                StopTransmitVisualization(UiText.Get("TXINTERRUPTEDRadioRestorationNotConfirmed"));
        }
        _stationServerStartedAtUtc = health.StartedAtUtc;
        _supportsStationAiSettings = health.Capabilities?.Contains(AgentCapability.AiSettings, StringComparer.OrdinalIgnoreCase) == true;
        _supportsStationSession = _agent is IAgentStationSessionClient &&
            health.Capabilities?.Contains(AgentCapability.StationSession, StringComparer.OrdinalIgnoreCase) == true;
        _supportsAiConversationPolicy = health.Capabilities?.Contains(AgentCapability.AiConversationPolicy, StringComparer.OrdinalIgnoreCase) == true;
        OnPropertyChanged(nameof(AiMessageLimitLabel));
        if (!_supportsStationSession) return;
        _observedOperatorActivity = null;
        _pendingQsoSuggestion = null;
        _qsoAssistant = null;
        OnPropertyChanged(nameof(SupportsStationSession));
    }

    internal async Task RefreshStationSessionAsync(CancellationToken cancellationToken)
    {
        if (!SupportsStationSession || _agent is not IAgentStationSessionClient client) return;
        long generation = _stationServerGeneration;
        try
        {
            StationSessionSnapshot snapshot = await client.GetStationSessionAsync(cancellationToken)
                .ConfigureAwait(true);
            if (generation == _stationServerGeneration)
            {
                ApplyStationSession(snapshot);
                await LoadSavedSessionDraftAsync(cancellationToken).ConfigureAwait(true);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or
            JsonException or OperationCanceledException)
        {
            if (!_lifetimeToken.IsCancellationRequested)
            {
                _stationSessionAvailable = false;
                StatusMessage = UiText.Get("ServerSessionUnavailable");
                NotifyStationSessionAvailability();
                RefreshQsoTimeline();
                NotifyObservedModeChanged();
                RaiseCommandStates();
            }
        }
    }

    internal void ApplyStationSession(StationSessionSnapshot snapshot)
    {
        if (_disposed || _closeRequested) return;
        if (_stationSession is { } current &&
            string.Equals(current.StationProfileId, snapshot.StationProfileId, StringComparison.Ordinal) &&
            snapshot.Revision < current.Revision) return;

        bool changed = _stationSession is null || _stationSession.Revision != snapshot.Revision ||
            !string.Equals(_stationSession.StationProfileId, snapshot.StationProfileId, StringComparison.Ordinal);
        if (_stationSession is { } previous && previous.StationProfileId != snapshot.StationProfileId)
        {
            PreserveDraftBeforeOwnerChange();
        }
        bool showAiSettings = snapshot.Mode == AgentRunMode.AiRobot && _stationSession?.Mode != AgentRunMode.AiRobot;
        _stationSession = snapshot;
        _stationSessionAvailable = true;
        if (changed) OnPropertyChanged(nameof(StationPolicySnapshot));
        _applyingStationSession = true;
        try
        {
            _selectedRunMode = snapshot.Mode;
            _cqRobotActive = ServerAutomationActive && snapshot.Mode == AgentRunMode.QsoRobot;
            _aiRobotActive = ServerAutomationActive && snapshot.Mode == AgentRunMode.AiRobot;
            if (ServerAutomationActive)
            {
                // Жизненный цикл серверного робота не принадлежит окну клиента.
                _ownsActiveReceive = false;
                _ownsActiveTransmission = false;
            }
            _qsoStartedAtUtc = snapshot.QsoStartedAtUtc;
            _qsoLogged = snapshot.Logged;
            QsoRemoteCallsign = snapshot.RemoteCallsign ?? "—";
            QsoPhaseText = Enum.TryParse(snapshot.Phase, out QsoPhase phase)
                ? FormatQsoPhase(phase) : UiText.Get("ServerSessionWaiting");
            QsoExplanation = DescribeStationSession(snapshot);
            if (!_serverDraftDirty && _connectionDraft is null) TransmitText = snapshot.DraftText;
            if (snapshot.Logged)
                ShowQsoCompletion(snapshot.RemoteCallsign, UiText.Get("QsoCompletionLoggedDetail"));
            else HideQsoCompletion();

            ApplyStationSessionTimeline(snapshot);
            ApplyStationSessionTransmission(snapshot);
            if (changed)
            {
                OperatorTrafficItem[] history = snapshot.History.Where(item => item.Confirmed)
                    .TakeLast(100).Reverse().Select(item => new OperatorTrafficItem(
                        item.TimestampUtc,
                        item.IsReceived ? OperatorTrafficDirection.Received : OperatorTrafficDirection.Transmitted,
                        item.Text, UiText.Get(item.IsReceived ? "QsoTimelineReceived" : "QsoTimelineSent"),
                        snapshot.Automation?.WordsPerMinute ?? 20, item.FrequencyHz)).ToArray();
                if (!TrafficMessages.SequenceEqual(history))
                {
                    TrafficMessages.Clear();
                    foreach (OperatorTrafficItem item in history) TrafficMessages.Add(item);
                }
                NotifyObservedModeChanged();
                OnPropertyChanged(nameof(TransmitState));
                OnPropertyChanged(nameof(IsAiRobotSessionReady));
                RefreshQsoTimeline();
            }
            ((AsyncRelayCommand)StopAfterCurrentQsoCommand).RaiseCanExecuteChanged();
            NotifyStationSessionAvailability();
            RaiseCommandStates();
            if (showAiSettings) _ = RefreshServerAiReadinessAsync();
            else if (snapshot.Mode != AgentRunMode.AiRobot || ServerAutomationActive) SetAiRobotReadinessIssue(null);
        }
        finally { _applyingStationSession = false; }
    }

    private static string DescribeStationSession(StationSessionSnapshot snapshot)
    {
        if (snapshot.ErrorCode is "restart_requires_confirmation" or "restart_transmission_unconfirmed")
            return UiText.Get("ServerSessionRestartPaused");
        if (UiText.FailureByCode(snapshot.ErrorCode) is { } failure) return failure;
        if (snapshot.Stage == "transmission_interrupted") return UiText.Get("ServerTxNotConfirmed");
        if (snapshot.ErrorCode is { Length: > 0 } error)
            return UiText.DecisionByCode(error) ?? UiText.Get("ServerSessionFaulted");
        if (snapshot.RunState == StationSessionRunState.Paused &&
            snapshot.Mode is AgentRunMode.QsoRobot or AgentRunMode.AiRobot &&
            UiText.DecisionByCode(snapshot.Stage) is { } reason) return reason;
        return UiText.Get(snapshot.RunState switch
        {
            StationSessionRunState.Faulted => "ServerSessionFaulted",
            StationSessionRunState.Pausing => "QsoModeSwitchPending",
            StationSessionRunState.Paused when snapshot.Mode is AgentRunMode.QsoRobot or AgentRunMode.AiRobot => "ServerSessionPaused",
            StationSessionRunState.Starting => "PreparingTheRadio",
            StationSessionRunState.Running => "ServerSessionRunning",
            _ when snapshot.Logged => "QsoCompletionLoggedDetail",
            _ when !string.IsNullOrWhiteSpace(snapshot.DraftText) => "QsoTimelineReview",
            _ => "ServerSessionWaiting"
        });
    }

    private void ApplyStationSessionTimeline(StationSessionSnapshot snapshot)
    {
        DateTimeOffset serverNow = snapshot.ServerTimeUtc == default ? DateTimeOffset.UtcNow : snapshot.ServerTimeUtc;
        StationAutomationSettings? settings = snapshot.Automation;
        AutomationTimelineSnapshot timeline = QsoRobotTimelinePresenter.Create(
            snapshot.Stage, snapshot.CqCallsSent, settings?.MaximumCqCalls ?? 3,
            snapshot.CqCycleNumber, settings?.InitiateCq ?? false,
            settings?.ReplyWaitSeconds ?? 25, settings?.ListenBetweenCqCyclesSeconds ?? 300,
            snapshot.DeadlineUtc, snapshot.StageStartedAtUtc ?? serverNow, serverNow,
            snapshot.StageDetail, snapshot.RemoteCallsign);
        if (snapshot.RunState == StationSessionRunState.Faulted ||
            snapshot.RunState == StationSessionRunState.Paused && snapshot.Mode is AgentRunMode.QsoRobot or AgentRunMode.AiRobot)
            timeline = timeline with
            {
                CurrentTitle = UiText.Get(snapshot.RunState == StationSessionRunState.Faulted
                    ? "ServerSessionFaulted" : "ServerSessionPausedTitle"),
                CurrentDetail = DescribeStationSession(snapshot),
                CurrentTiming = "—",
                CurrentProgressPercent = 0,
                NextTitle = UiText.Get("NoActionsPlanned"),
                NextDetail = UiText.Get("ANewAutomaticSessionRequiresASeparateStart"),
                NextTiming = "—"
            };
        ApplyAutomationTimeline(timeline);
        CqRobotActivity = timeline.CurrentTitle;
        CqRobotCurrentAction = timeline.CurrentDetail;
        CqRobotNextAction = timeline.NextTitle;
        CqRobotTransmitText = snapshot.TransmitText ?? snapshot.DraftText;
        QsoRobotState = DescribeStationSession(snapshot);
    }

    private void ApplyStationSessionTransmission(StationSessionSnapshot snapshot)
    {
        if (_radioSafetyFault || snapshot.ErrorCode is "safe_rx_unconfirmed" or "restart_transmission_unconfirmed")
        {
            string warning = UiText.Get("TXINTERRUPTEDRadioRestorationNotConfirmed");
            if (IsTransmitLiveActive || TransmitLiveState != warning) StopTransmitVisualization(warning);
            return;
        }
        if (snapshot.TransmitStartedAtUtc is { } started && !string.IsNullOrWhiteSpace(snapshot.TransmitText))
        {
            if (_observedServerTxStartedAtUtc == started && _observedServerTxText == snapshot.TransmitText) return;
            _observedServerTxStartedAtUtc = started;
            _observedServerTxText = snapshot.TransmitText;
            _observedServerTxSequence = snapshot.History.LastOrDefault(item =>
                !item.IsReceived && !item.Confirmed && item.Text == snapshot.TransmitText)?.Sequence;
            StationAutomationSettings? settings = snapshot.Automation;
            PrepareTransmitVisualization(snapshot.TransmitText, settings?.WordsPerMinute ?? 20,
                settings?.HumanizedTiming ?? false, settings?.TimingSeed ?? 0);
            DateTimeOffset now = snapshot.ServerTimeUtc == default ? DateTimeOffset.UtcNow : snapshot.ServerTimeUtc;
            StartTransmitVisualizationFromHardware(now > started ? now - started : TimeSpan.Zero);
        }
        else if (_observedServerTxStartedAtUtc is { } previousStart)
        {
            bool confirmed = snapshot.History.Any(item => !item.IsReceived && item.Confirmed &&
                item.Text == _observedServerTxText && (_observedServerTxSequence is { } id
                    ? item.Sequence == id : item.TimestampUtc >= previousStart));
            _observedServerTxStartedAtUtc = null;
            _observedServerTxText = null;
            _observedServerTxSequence = null;
            if (confirmed) CompleteTransmitVisualization(UiText.Get("TXCOMPLETECATConfirmedReturnToRX"));
            else StopTransmitVisualization(UiText.Get(snapshot.Stage == "stopped" ? "TXSTOPPEDCATConfirmedReturnToRX" :
                "ServerTxNotConfirmed"));
        }
    }

    private bool RenderStationSessionTimeline()
    {
        if (!SupportsStationSession || _stationSession is not { } snapshot || !IsAgentOnline) return false;
        foreach (StationSessionExchange item in snapshot.History.TakeLast(8))
            QsoTimelineRows.Add(new(UiText.Get(!item.Confirmed ? "ServerSessionUnconfirmed" :
                item.IsReceived ? "QsoTimelineReceived" : "QsoTimelineSent"), item.Text,
                item.Confirmed ? "#91A3B3" : "#FFC477"));
        if (!_stationSessionAvailable)
            QsoTimelineRows.Add(new(UiText.Get("StationDisconnected"), UiText.Get("ServerSessionUnavailable"), "#FFC477"));
        else if (snapshot.Logged)
            QsoTimelineRows.Add(new(QsoCompletionTitle, QsoCompletionDetail, "#58DFC0"));
        else
        {
            QsoTimelineRows.Add(new("● " + (IsTransmitLiveActive ? UiText.Get("QsoTimelineTransmitting") : QsoPhaseText),
                IsTransmitLiveActive ? snapshot.TransmitText ?? snapshot.DraftText :
                string.IsNullOrWhiteSpace(snapshot.DraftText) ? QsoExplanation : TransmitText, "#FFC477"));
            foreach (StationSessionExpectation turn in snapshot.Expectations)
                QsoTimelineRows.Add(new(UiText.Get(turn.IsReceived ? "QsoTimelineExpectedRx" : "QsoTimelineExpectedTx"),
                    turn.Text, "#72CBB0"));
        }
        OnPropertyChanged(nameof(QsoTimelineTitle));
        return true;
    }

    private async Task EnsureStationSessionControlAsync(bool allowPause = true)
    {
        if (_readOnlyObserver || !_operatorCredentialAllowed)
            throw new InvalidOperationException(UiText.Get("ObserverReadOnlyDetail"));
        if (!SupportsStationSession || !_stationSessionAvailable)
            throw new InvalidOperationException(UiText.Get("ServerSessionUnavailable"));
        if (ServerAutomationActive)
        {
            if (!allowPause) throw new InvalidOperationException(UiText.Get("AutomationReadOnly"));
            IAgentStationSessionClient client = (IAgentStationSessionClient)_agent;
            ApplyStationSession(await client.PauseStationSessionAsync(new(), _lifetimeToken).ConfigureAwait(true));
            StatusMessage = UiText.Get("QsoModeSwitchPending");
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(80));
            while (ServerAutomationActive)
            {
                await Task.Delay(200, deadline.Token).ConfigureAwait(true);
                ApplyStationSession(await client.GetStationSessionAsync(deadline.Token).ConfigureAwait(true));
            }
        }
        ApplyStatus(await _agent.GetStatusAsync(_lifetimeToken).ConfigureAwait(true));
        if (HasControl) return;
        if (_observedLease is not null)
            throw new InvalidOperationException(UiText.Get("ServerSessionOtherOperator"));
        OperatorLeaseResponse lease = await _agent.AcquireLeaseAsync(
            new(_controlClientName, DesktopLeaseDurationSeconds), _lifetimeToken).ConfigureAwait(true);
        ApplyOwnedLease(lease);
        int generation = ++_controlLeaseGeneration;
        _leaseRenewTask = RenewControlLeaseAsync(generation, _lifetimeToken);
    }

    private async Task ChangeStationSessionModeAsync(AgentRunMode mode)
    {
        bool resume = ServerAutomationActive || _stationSession?.RemoteCallsign is not null;
        await RunUiOperationAsync(UiText.Get("QsoModeSwitchPending"), async () =>
        {
            await EnsureStationSessionControlAsync().ConfigureAwait(true);
            await UpdateStationSessionAsync(mode).ConfigureAwait(true);
        }).ConfigureAwait(true);
        if (SelectedRunMode != mode || !HasControl || !resume) return;
        if (mode == AgentRunMode.QsoRobot) await StartCqRobotAsync().ConfigureAwait(true);
        else if (mode == AgentRunMode.AiRobot) await StartAiRobotAsync().ConfigureAwait(true);
    }

    private async Task UpdateStationSessionAsync(AgentRunMode mode, bool prepareCq = false,
        bool reset = false, long? receiveSequence = null)
    {
        if (prepareCq) _serverDraftSaveDelay?.Cancel();
        await _stationSessionMutation.WaitAsync(_lifetimeToken).ConfigureAwait(true);
        try
        {
            IAgentStationSessionClient client = (IAgentStationSessionClient)_agent;
            StationSessionSnapshot current = await client.GetStationSessionAsync(_lifetimeToken).ConfigureAwait(true);
            string? edited = _serverDraftDirty || prepareCq && _connectionDraft is not null ? TransmitText : null;
            PendingSessionDraft? pending = edited is null ? null :
                prepareCq && _connectionDraft is not null ? _connectionDraft :
                await PreserveSessionDraftAsync(edited, _lifetimeToken).ConfigureAwait(true);
            if (prepareCq && pending is not null) ShowSavedSessionDraft(pending);
            if (edited is not null && (current.StationProfileId != _stationSession?.StationProfileId ||
                current.DraftText != _serverDraftBaseline && current.DraftText != edited))
            {
                if (pending is not null) ShowSavedSessionDraft(pending);
                throw new InvalidOperationException(UiText.Get("ServerSessionDraftConflict"));
            }
            StationSessionSnapshot result = await client.UpdateStationSessionAsync(
                _controlLeaseToken ?? throw new InvalidOperationException(UiText.Get("ServerSessionOtherOperator")),
                new(current.Revision, mode, prepareCq ? null : edited,
                    prepareCq, reset, receiveSequence), _lifetimeToken).ConfigureAwait(true);
            if (edited == TransmitText || prepareCq && edited is null)
            {
                _serverDraftDirty = false;
                if (prepareCq)
                {
                    _connectionDraft = null;
                    _serverDraftIdentity = null;
                }
            }
            ApplyStationSession(result);
            if (pending is not null)
            {
                if (!prepareCq && result.DraftText == edited) await ForgetSessionDraftAsync(pending, _lifetimeToken).ConfigureAwait(true);
                else ShowSavedSessionDraft(pending);
            }
        }
        finally { _stationSessionMutation.Release(); }
    }

    private void ScheduleServerDraftSave(PendingSessionDraft? recovered = null)
    {
        if (_applyingStationSession || _readOnlyObserver || _disposed || _closeRequested) return;
        if (PreserveConnectionDraftEdit()) return;
        if (!SupportsStationSession || !HasControl || ServerAutomationActive ||
            _stationSession is not { } snapshot) return;
        if (!_serverDraftDirty)
        {
            _serverDraftBaseline = snapshot.DraftText;
            _serverDraftRevision = snapshot.Revision;
            _serverDraftIdentity = recovered ?? new(snapshot.StationProfileId, _operatorProfile?.Callsign ?? "", "", Guid.NewGuid());
        }
        _serverDraftDirty = true;
        _serverDraftSaveDelay?.Cancel();
        _serverDraftSaveDelay = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _ = SaveServerDraftAsync(_serverDraftSaveDelay);
    }

    private async Task SaveServerDraftAsync(CancellationTokenSource delay)
    {
        try
        {
            await Task.Delay(350, delay.Token).ConfigureAwait(true);
            await _stationSessionMutation.WaitAsync(delay.Token).ConfigureAwait(true);
            try
            {
                if (!HasControl || _stationSession is not { } current || !_serverDraftDirty) return;
                PendingSessionDraft? pending = await PreserveSessionDraftAsync(TransmitText, delay.Token).ConfigureAwait(true);
                if (current.Revision != _serverDraftRevision && current.DraftText != _serverDraftBaseline)
                {
                    ShowSavedSessionDraft(pending);
                    StatusMessage = UiText.Get("ServerSessionDraftConflict");
                    return;
                }
                string draft = TransmitText;
                StationSessionSnapshot saved = await ((IAgentStationSessionClient)_agent).UpdateStationSessionAsync(
                    _controlLeaseToken!, new(current.Revision, current.Mode, draft), delay.Token).ConfigureAwait(true);
                if (draft == TransmitText) _serverDraftDirty = false;
                await ForgetSessionDraftAsync(pending, delay.Token).ConfigureAwait(true);
                ApplyStationSession(saved);
            }
            finally { _stationSessionMutation.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or
            UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            StatusMessage = UiText.Get(exception is HttpRequestException { StatusCode: HttpStatusCode.Conflict }
                ? "ServerSessionDraftConflict" : "ServerSessionDraftUnsaved");
        }
        finally
        {
            if (ReferenceEquals(_serverDraftSaveDelay, delay)) _serverDraftSaveDelay = null;
            delay.Dispose();
        }
    }

    private Task PauseServerSessionAfterQsoAsync() => RunUiOperationAsync(
        UiText.Get("StopAfterCurrentQsoRequested"), async () => ApplyStationSession(
            await ((IAgentStationSessionClient)_agent).PauseStationSessionAsync(new(true), _lifetimeToken)
                .ConfigureAwait(true)));

    private Task ResetServerQsoAsync() => RunUiOperationAsync(UiText.Get("QsoModeSwitchPending"), async () =>
    {
        await EnsureStationSessionControlAsync().ConfigureAwait(true);
        await UpdateStationSessionAsync(SelectedRunMode, reset: true).ConfigureAwait(true);
    });

    private async Task RecoverStationSessionAsync()
    {
        if (!IsSessionRecoveryAvailable || _readOnlyObserver || !_operatorCredentialAllowed || !_confirmSessionRecovery()) return;
        await RunUiOperationAsync(UiText.Get("ServerSessionRecovering"), async () =>
        {
            await EnsureStationSessionControlAsync().ConfigureAwait(true);
            IAgentStationSessionClient client = (IAgentStationSessionClient)_agent;
            StationSessionSnapshot fresh = await client.GetStationSessionAsync(_lifetimeToken).ConfigureAwait(true);
            StationSessionSnapshot recovered = await client.RecoverStationSessionAsync(_controlLeaseToken!,
                new(fresh.Revision), _lifetimeToken).ConfigureAwait(true);
            _serverDraftDirty = false;
            ApplyStationSession(recovered);
        }).ConfigureAwait(true);
    }

    private async Task PrepareServerQsoAsync(OperatorTrafficItem traffic)
    {
        await RunUiOperationAsync(UiText.Get("QsoModeSwitchPending"), async () =>
        {
            await EnsureStationSessionControlAsync().ConfigureAwait(true);
            StationSessionExchange? received = _stationSession?.History.LastOrDefault(item => item.IsReceived &&
                item.Confirmed && item.Text == traffic.Text && item.TimestampUtc == traffic.Timestamp);
            if (received is null) throw new InvalidOperationException(UiText.Get("ServerSessionMessageExpired"));
            await UpdateStationSessionAsync(AgentRunMode.SemiAutomatic, receiveSequence: received.Sequence)
                .ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task GiveServerCqAsync()
    {
        await RunUiOperationAsync(UiText.Get("CQPrepared"), async () =>
        {
            await UpdateStationSessionAsync(AgentRunMode.SemiAutomatic, prepareCq: true).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private Task StartServerCqAsync(CqRobotArmPreview preview) => StartServerAutomationAsync(AgentRunMode.QsoRobot,
        new(preview.FrequencyHz, preview.RfPowerLevel, preview.WordsPerMinute, preview.SessionDurationSeconds,
            preview.InitiateCq, preview.MaximumCqCalls, preview.QuietSeconds, preview.ReplyWaitSeconds,
            preview.CycleListenSeconds, HumanizedTiming: preview.HumanizedTiming, TimingSeed: preview.TimingSeed,
            WorkedBeforeWindowHours: _operatingPreferences.WorkedBeforeWindowHours,
            ExchangeTimeoutSeconds: _operatingPreferences.RobotExchangeTimeoutSeconds,
            ClosingTimeoutSeconds: _operatingPreferences.RobotClosingTimeoutSeconds,
            MaximumPhaseRetries: _operatingPreferences.RobotMaximumPhaseRetries,
            CooldownSeconds: _operatingPreferences.RobotCooldownSeconds));

    private static string? ServerAiConfigurationIssue(AgentAiSettingsResponse configuration)
    {
        AgentAiSettings settings = configuration.Settings;
        if (!settings.Enabled) return UiText.Get("AiEnableAtStation");
        if (settings.ConversationStyle == "formal") return null;
        var provider = CWCopilot.AI.AiProviderCatalog.GetRequired(settings.ProviderId);
        if (provider.Protocol == CWCopilot.AI.AiProviderProtocol.Offline) return null;
        if (!settings.PreviewEnabled) return UiText.Get("AllowAddressedCWTextToBeSentToTheSelectedAIProvider");
        if (string.IsNullOrWhiteSpace(settings.Model)) return UiText.Get("AiRobotModelMissing");
        return provider.RequiresCredential && !configuration.HasCredential ? UiText.Get("YourAPIKeyIsRequired") : null;
    }

    private async Task RefreshServerAiReadinessAsync()
    {
        if (!_supportsStationAiSettings || _agent is not IAgentAiSettingsClient client ||
            _selectedRunMode != AgentRunMode.AiRobot || ServerAutomationActive || _disposed) return;
        long request = ++_aiReadinessRequest;
        long server = _stationServerGeneration;
        string? issue;
        try { issue = ServerAiConfigurationIssue(await client.GetAiSettingsAsync(_lifetimeToken).ConfigureAwait(true)); }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException or
            JsonException or OperationCanceledException or ArgumentException)
        { issue = UiText.Get("ServerAiSettingsUnavailable"); }
        if (!_disposed && !_closeRequested && request == _aiReadinessRequest && server == _stationServerGeneration &&
            _selectedRunMode == AgentRunMode.AiRobot && !ServerAutomationActive) SetAiRobotReadinessIssue(issue);
    }

    private async Task StartServerAiAsync()
    {
        AgentAiSettingsResponse? configuration = null;
        if (_supportsStationAiSettings && _agent is IAgentAiSettingsClient settingsClient)
        {
            bool loaded = false;
            await RunUiOperationAsync(UiText.Get("LoadingSettings"), async () =>
            {
                configuration = await settingsClient.GetAiSettingsAsync(_lifetimeToken).ConfigureAwait(true);
                string? issue = ServerAiConfigurationIssue(configuration);
                SetAiRobotReadinessIssue(issue);
                if (issue is not null) throw new InvalidOperationException(issue);
                loaded = true;
            }).ConfigureAwait(true);
            if (!loaded) return;
        }
        AiRobotArmPreview preview;
        try
        {
            preview = ParseAiRobotPreview(configuration is null ? UiText.Get("ServerAiProvider") :
            configuration.Settings.ConversationStyle == "formal" ? UiText.Get("AiStyleFormal") :
            CWCopilot.AI.AiProviderCatalog.GetRequired(configuration.Settings.ProviderId).DisplayName);
        }
        catch (ArgumentException exception) { StatusMessage = UiText.DescribeFailure(exception); return; }
        if (!_confirmAiRobotArm(preview)) return;
        await StartServerAutomationAsync(AgentRunMode.AiRobot,
            new(preview.FrequencyHz, preview.RfPowerLevel, preview.WordsPerMinute, preview.SessionDurationSeconds,
                preview.InitiateCq, preview.MaximumCqCalls, preview.ListenBeforeTransmitSeconds,
                preview.ReplyWaitSeconds, preview.ListenBetweenCqCyclesSeconds,
                HumanizedTiming: preview.HumanizedTiming, TimingSeed: preview.TimingSeed,
                WorkedBeforeWindowHours: _operatingPreferences.WorkedBeforeWindowHours,
                ExchangeTimeoutSeconds: _operatingPreferences.RobotExchangeTimeoutSeconds,
                ClosingTimeoutSeconds: _operatingPreferences.RobotClosingTimeoutSeconds,
                MaximumPhaseRetries: _operatingPreferences.RobotMaximumPhaseRetries,
                CooldownSeconds: _operatingPreferences.RobotCooldownSeconds,
                MaximumAiMessages: preview.MaximumMessages,
                MaximumAiHistoryTurns: configuration?.Settings.MaximumHistoryTurns ?? 6,
                RemoteCallsign: preview.RemoteCallsign)).ConfigureAwait(true);
    }

    private Task StartServerAutomationAsync(AgentRunMode mode, StationAutomationSettings settings) =>
        RunUiOperationAsync(UiText.Get("ServerSessionStarting"), async () =>
        {
            if (!_robotCredentialAllowed || !HasControl || !_stationSessionAvailable || ServerAutomationActive)
                throw new InvalidOperationException(UiText.Get("ServerSessionCannotStart"));
            await UpdateStationSessionAsync(mode).ConfigureAwait(true);
            IAgentStationSessionClient client = (IAgentStationSessionClient)_agent;
            if (_stationSession?.Automation is { } saved)
                settings = settings with
                {
                    Schedule = saved.Schedule,
                    Correspondents = saved.Correspondents,
                    MaximumTotalTransmissions = saved.MaximumTotalTransmissions
                };
            // Ответ на запуск может потеряться после передачи lease серверу. Закрытие
            // окна в таком случае не должно посылать STOP из-за прежнего владения RX.
            _ownsActiveReceive = false;
            StationSessionSnapshot started = await client.StartStationSessionAsync(_controlLeaseToken!,
                new(_stationSession!.Revision, mode, settings, true), _lifetimeToken).ConfigureAwait(true);
            // Сервер атомарно передал право управления своему движку.
            _controlLeaseToken = null;
            _controlLeaseGeneration++;
            _ownsActiveReceive = false;
            _ownsActiveTransmission = false;
            HasControl = false;
            ApplyStationSession(started);
            ApplyStatus(await _agent.GetStatusAsync(_lifetimeToken).ConfigureAwait(true));
        });
}
