using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using CWCopilot.Agent.Client;
using CWCopilot.AI;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Runtime.Ai;
using CWCopilot.Runtime.Qso;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private const int MaximumTimelineItems = 300;
    private const int MaximumQsoReceiveBufferCharacters = 600;
    private const int DesktopLeaseDurationSeconds = 120;
    private static readonly TimeSpan DesktopLeaseRenewInterval = TimeSpan.FromSeconds(45);
    private readonly IAgentApiClient _agent;
    private readonly SynchronizationContext _uiContext;
    private readonly Action<string>? _diagnosticLog;
    private readonly Func<CqRobotArmPreview, bool> _confirmCqRobotArm;
    private readonly Func<AiRobotArmPreview, bool> _confirmAiRobotArm;
    private readonly Func<OperatorHandoffSummary, bool> _confirmControlHandoff;
    private readonly Func<bool> _confirmSessionRecovery;
    private readonly TimeSpan _transmissionSafetyMargin;
    private readonly AiProviderSettingsStore _aiSettingsStore;
    private readonly IAiCredentialStore _aiCredentialStore;
    private readonly AiConversationProviderFactory _aiProviderFactory;
    private DesktopOperatingPreferencesStore? _operatingPreferencesStore;
    private readonly DesktopCwStylePreferencesStore? _cwStylePreferencesStore;
    private readonly string _agentLocationLabel;
    private readonly string _controlClientName;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly object _lifecycleSync = new();
    private Task? _initializationTask;
    private Task? _watchTask;
    private DesktopOperatingPreferences _operatingPreferences = new();
    private CancellationTokenSource? _operatingPreferencesSaveDelay;
    private bool _operatingPreferencesLoaded;
    private bool _applyingOperatingPreferences;
    private Task? _leaseRenewTask;
    private Task? _handoffClaimTask;
    private string? _controlLeaseToken;
    private string? _handoffClaimToken;
    private string? _reviewedHandoffRequestId;
    private bool _handoffReviewInFlight;
    private int _controlLeaseGeneration;
    private OperatorLeaseSummary? _observedLease;
    private OperatorProfile? _operatorProfile;
    private Dictionary<string, int> _maximumRfPowerLevelsByBand =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    private readonly List<AgentLogbookEntry> _knownLogbookEntries = [];
    private readonly HashSet<string> _knownLogbookKeys = new(StringComparer.Ordinal);
    private int _qsoLogCount;
    private StandardQsoAssistant? _qsoAssistant;
    private QsoSuggestion? _pendingQsoSuggestion;
    private bool _qsoLogged;
    private AiProviderSettings _aiSettings = new();
    private AiConversationProviderHandle? _aiProviderHandle;
    private AiRobotSession? _aiRobotSession;
    private string? _aiRemoteCallsign;
    private DateTimeOffset? _qsoStartedAtUtc;
    private string _qsoReceiveBuffer = string.Empty;
    private string _agentState = UiText.Get("Connecting");
    private string _radioState = UiText.Get("Unknown");
    private bool _radioSafetyFault;
    private string _radioCapabilityNotice = string.Empty;
    private string _audioState = UiText.Get("Unknown");
    private string _audioLevel = "—";
    private AgentAudioVisualizationFrame? _audioVisualizationFrame;
    private double _audioRmsPercent;
    private double _audioPeakPercent;
    private double? _smoothedAudioRmsDbfs;
    private double? _heldAudioPeakDbfs;
    private string _operatorCallsign = UiText.Get("NotConfigured");
    private string _hardwareConfiguration = UiText.Get("NotLoaded");
    private string _qsoLogSummary = UiText.Get("AdifNotLoaded");
    private string _qsoPhase = UiText.Get("ManualMode");
    private string _qsoRemoteCallsign = "—";
    private string _qsoExplanation =
        UiText.Get("SemiAutomaticHintsDisabled");
    private AgentRunMode _selectedRunMode = AgentRunMode.Manual;
    private BandSelectionItem? _selectedBand;
    private string _bandHint = UiText.Get("SelectAmateurBand");
    private string _frequencyText = "144050000";
    private string _squelchText = "0";
    private string _transmitText = "CQ DE ";
    private string _transmitWpmText = "20";
    private bool _useHumanizedCwTiming;
    private bool _supportsHumanizedCwTiming;
    private string _transmitPowerText = "13";
    private string _transmitState =
        UiText.Get("ManualSendHint");
    private string _transmitLiveState = UiText.Get("TxNotStarted");
    private string _transmitTextCompleted = string.Empty;
    private string _transmitTextCurrent = string.Empty;
    private string _transmitTextPending = string.Empty;
    private string _transmitMorseCompleted = string.Empty;
    private string _transmitMorseCurrent = string.Empty;
    private string _transmitMorsePending = string.Empty;
    private string _transmitProgressTime =
        UiText.Format("TransmitDurationProgress", 0d, 0d);
    private double _transmitProgressPercent;
    private bool _isTransmitAnimationRunning;
    private bool _isTransmitLiveActive;
    private readonly object _transmitVisualizationSync = new();
    private bool _isTransmitHardwareStartPending;
    private long _transmitAnimationVersion;
    private CwTransmitVisualizationPlan? _transmitVisualizationPlan;
    private string _qsoRobotState = UiText.Get("QsoRobotTxDisabled");
    private string _cqMaximumCallsText = "3";
    private string _cqQuietSecondsText = "60";
    private string _cqReplySecondsText = "25";
    private string _cqCycleSecondsText = "300";
    private string _cqSessionSecondsText = "3600";
    private string _aiRobotRemoteCallsignText = string.Empty;
    private string _aiRobotSessionSecondsText = "3600";
    private string _aiRobotMaximumMessagesText = "3";
    private string _aiRobotMaximumCqCallsText = "3";
    private string _aiRobotQuietSecondsText = "60";
    private string _aiRobotReplySecondsText = "25";
    private string _aiRobotCycleSecondsText = "300";
    private QsoRobotStrategySelectionItem _selectedQsoRobotStrategy =
        new(false, UiText.Get("ReplyOnly"));
    private QsoRobotStrategySelectionItem _selectedAiRobotStrategy =
        new(false, UiText.Get("ReplyOnly"));
    private string _cqRobotStage = UiText.Get("CqRobotNotStarted");
    private string _cqRobotActivity = UiText.Get("ManualModeUpper");
    private string _cqRobotCurrentAction =
        UiText.Get("AutomaticCallsDisabled");
    private string _cqRobotTransmitText = "—";
    private string _cqRobotNextAction =
        UiText.Get("StartReceiveOrSendManually");
    private string _cqRobotPlan =
        UiText.Get("EachTransmissionExplicit");
    private string _cqRobotStageCode = "idle";
    private string? _pendingRobotTransmitText;
    private string? _pendingAiTransmitText;
    private long? _confirmedRadioFrequencyHz;
    private int _cqCallsSent;
    private int _cqMaximumCalls = 3;
    private int _cqCycleNumber = 1;
    private DateTimeOffset? _cqRobotDeadlineUtc;
    private DateTimeOffset _cqRobotStageStartedUtc = DateTimeOffset.UtcNow;
    private string? _cqRobotProgressDetail;
    private string? _cqRobotProgressRemoteCallsign;
    private bool _cqRobotInitiateCq;
    private int _cqRobotReplyWaitSeconds = 25;
    private int _cqRobotCycleListenSeconds = 300;
    private string _automationCurrentTitle = UiText.Get("AutomationDisabled");
    private string _automationCurrentDetail =
        UiText.Get("SelectAutomaticMode");
    private string _automationCurrentTiming = "—";
    private double _automationCurrentProgressPercent;
    private string _automationNextTitle = UiText.Get("NoActionsPlanned");
    private string _automationNextDetail =
        UiText.Get("AutomaticTxInactive");
    private string _automationNextTiming = "—";
    private string _automationFollowingTitle = UiText.Get("Waiting");
    private string _automationFollowingDetail =
        UiText.Get("ScenarioAfterStart");
    private string _automationFollowingTiming = "—";
    private AgentRadioMode _selectedMode = AgentRadioMode.Cw;
    private string _statusMessage = UiText.Get("StartingInterface");
    private string _controlState =
        UiText.Get("LoadingControlState");
    private string _emergencyStopButtonText = "STOP";
    private int _emergencyStopRequests;
    private bool _hasControl;
    private bool _isAgentOnline;
    private bool _isSimulationAgent;
    private bool _isListening;
    private bool _isBusy;
    private bool _ownsActiveReceive;
    private bool _ownsActiveTransmission;
    private bool _aiPreviewInFlight;
    private bool _qsoRobotCapabilityEnabled;
    private bool _operatorCredentialAllowed = true;
    private bool _readOnlyObserver;
    private bool _robotCredentialAllowed = true;
    private bool _hasConfiguredOperator;
    private bool _textCwTransmitCapabilityEnabled;
    private bool _cqRobotActive;
    private bool _aiRobotActive;
    private bool _hasAiRobotReadinessIssue;
    private string _aiRobotReadinessMessage = string.Empty;
    private bool _isQsoCompletionVisible;
    private string _qsoCompletionTitle = string.Empty;
    private string _qsoCompletionDetail = string.Empty;
    private RobotSessionControl? _activeRobotSessionControl;
    private long _aiSessionVersion;
    private bool _closeRequested;
    private bool _disposed;

    public event Action<AgentEvent>? AgentEventReceived;
    public event Action<string>? AgentConnectionLost;
    public event Action<QsoLifecycleNotification>? QsoStarted;

    public long? ConfirmedRadioFrequencyHz => _confirmedRadioFrequencyHz;

    public MainWindowViewModel(
        IAgentApiClient agent,
        SynchronizationContext? synchronizationContext = null,
        Action<string>? diagnosticLog = null,
        Func<CqRobotArmPreview, bool>? confirmCqRobotArm = null,
        Func<AiRobotArmPreview, bool>? confirmAiRobotArm = null,
        TimeSpan? transmissionSafetyMargin = null,
        AiProviderSettingsStore? aiSettingsStore = null,
        IAiCredentialStore? aiCredentialStore = null,
        AiConversationProviderFactory? aiProviderFactory = null,
        bool remoteAgent = false,
        string? controlClientName = null,
        Func<OperatorHandoffSummary, bool>? confirmControlHandoff = null,
        DesktopOperatingPreferencesStore? operatingPreferencesStore = null,
        DesktopCwStylePreferencesStore? cwStylePreferencesStore = null,
        Func<bool>? confirmSessionRecovery = null,
        PendingSessionDraftStore? pendingSessionDraftStore = null)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        TrafficMessages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CanPrepareReceivedQso));
        InitializePresentation();
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(QsoPhaseText) or nameof(QsoRemoteCallsign) or
                nameof(QsoExplanation) or nameof(IsTransmitLiveActive) or nameof(TransmitText) or
                nameof(QsoCompletionDetail) or nameof(IsQsoCompletionVisible) or
                nameof(IsAgentOnline) or nameof(IsListening) or nameof(HasControl)) RefreshQsoTimeline();
        };
        TrafficMessages.CollectionChanged += (_, _) => RefreshQsoTimeline();
        _lifetimeToken = _lifetime.Token;
        _uiContext = synchronizationContext ?? SynchronizationContext.Current ??
            new SynchronizationContext();
        _diagnosticLog = diagnosticLog;
        _confirmCqRobotArm = confirmCqRobotArm ?? (_ => false);
        _confirmAiRobotArm = confirmAiRobotArm ?? (_ => false);
        _confirmControlHandoff = confirmControlHandoff ?? (_ => false);
        _confirmSessionRecovery = confirmSessionRecovery ?? (() => false);
        _pendingSessionDraftStore = pendingSessionDraftStore;
        RestoreSavedSessionDraftCommand = new AsyncRelayCommand(RestoreSavedSessionDraftAsync,
            () => HasSavedSessionDraft && HasControl && !ServerAutomationActive && !IsBusy && !_readOnlyObserver);
        DiscardSavedSessionDraftCommand = new AsyncRelayCommand(DiscardSavedSessionDraftAsync,
            () => HasSavedSessionDraft && !IsBusy);
        _transmissionSafetyMargin = transmissionSafetyMargin ?? TimeSpan.FromSeconds(15);
        CWCopilotDataPaths dataPaths =
            DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory);
        _aiSettingsStore = aiSettingsStore ?? new AiProviderSettingsStore(
            Path.Combine(dataPaths.UserSettingsDirectory, "ai.json"));
        _aiCredentialStore = aiCredentialStore ?? new WindowsCredentialManagerAiStore(
            DesktopInstanceContext.CredentialPrefix("AI"));
        _aiProviderFactory = aiProviderFactory ?? new AiConversationProviderFactory();
        _operatingPreferencesStore = operatingPreferencesStore;
        _cwStylePreferencesStore = cwStylePreferencesStore;
        _agentLocationLabel = UiText.Get(remoteAgent ? "RemoteAgent" : "LocalAgent");
        _controlClientName = string.IsNullOrWhiteSpace(controlClientName)
            ? $"CWCopilot Desktop · {Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}"
            : controlClientName.Trim();
        if (_transmissionSafetyMargin <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(transmissionSafetyMargin),
                UiText.Get("TheTXWatchdogMarginMustBePositive"));
        }
        foreach (CwBandRecommendation band in IaruRegion1CwBandCatalog.Bands)
        {
            AvailableBands.Add(new BandSelectionItem(band));
        }
        foreach (AgentRadioMode mode in Enum.GetValues<AgentRadioMode>())
        {
            AvailableModes.Add(mode);
        }
        _selectedBand = AvailableBands.First(static band => band.Name == "2 m");
        _bandHint = _selectedBand.CwRange;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        TakeControlCommand = new AsyncRelayCommand(TakeControlAsync, CanTakeControl);
        ReleaseControlCommand = new AsyncRelayCommand(ReleaseControlAsync, CanReleaseControl);
        StartListeningCommand = new AsyncRelayCommand(
            StartListeningAsync,
            () => !IsBusy && IsAgentOnline && !_readOnlyObserver && !ReceiveControlBusy);
        StopListeningCommand = new AsyncRelayCommand(
            StopListeningAsync,
            () => !IsBusy && IsAgentOnline && HasControl && !_readOnlyObserver);
        EmergencyStopCommand = new AsyncRelayCommand(
            EmergencyStopAsync,
            () => !_readOnlyObserver && IsAgentOnline,
            allowConcurrent: true);
        SendCwCommand = new AsyncRelayCommand(SendCwAsync, CanSendCw);
        GiveCqCommand = new AsyncRelayCommand(GiveCqAsync, CanGiveCq);
        StartCqRobotCommand = new AsyncRelayCommand(StartCqRobotAsync, CanStartCqRobot);
        StartAiRobotCommand = new AsyncRelayCommand(StartAiRobotAsync, CanStartAiRobot);
        StopAfterCurrentQsoCommand = new AsyncRelayCommand(
            StopAfterCurrentQsoAsync,
            () => CanPauseServerSession || _activeRobotSessionControl is
            { StopAfterCurrentQsoRequested: false });
        ResetQsoCommand = new AsyncRelayCommand(ResetQsoAsync);
        RecoverStationSessionCommand = new AsyncRelayCommand(RecoverStationSessionAsync,
            () => IsSessionRecoveryAvailable && !IsBusy && !_readOnlyObserver && _operatorCredentialAllowed);
        UpdateIdleTransmitVisualization();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<string> DecodedMessages { get; } = [];

    public ObservableCollection<OperatorTrafficItem> TrafficMessages { get; } = [];
    public bool CanPrepareReceivedQso => IsAgentOnline && !IsBusy && !_readOnlyObserver &&
        (HasControl || CanTakeControl()) && TrafficMessages.Any(item => item.IsReceived);

    public ObservableCollection<string> Timeline { get; } = [];

    public ObservableCollection<AgentRadioMode> AvailableModes { get; } = [];

    public ObservableCollection<BandSelectionItem> AvailableBands { get; } = [];

    public IReadOnlyList<RunModeSelectionItem> AvailableRunModes { get; } =
    [
        new(AgentRunMode.Manual, UiText.Get("Manual")),
        new(AgentRunMode.SemiAutomatic, UiText.Get("SemiAutomatic")),
        new(AgentRunMode.QsoRobot, "QSO-robot"),
        new(AgentRunMode.AiRobot, "AI-robot")
    ];

    public IReadOnlyList<QsoRobotStrategySelectionItem> AvailableQsoRobotStrategies { get; } =
    [
        new(false, UiText.Get("ReplyOnly")),
        new(true, UiText.Get("ReplyAndCallCq"))
    ];

    public ICommand RefreshCommand { get; }

    public ICommand TakeControlCommand { get; }

    public ICommand ReleaseControlCommand { get; }

    public ICommand StartListeningCommand { get; }

    public ICommand StopListeningCommand { get; }

    public ICommand EmergencyStopCommand { get; }

    public ICommand SendCwCommand { get; }

    public ICommand GiveCqCommand { get; }

    public ICommand StartCqRobotCommand { get; }

    public ICommand StartAiRobotCommand { get; }

    public ICommand StopAfterCurrentQsoCommand { get; }

    public ICommand ResetQsoCommand { get; }

    public string AgentState
    {
        get => _agentState;
        private set => SetDisplayField(ref _agentState, value);
    }

    public string RadioState
    {
        get => _radioState;
        private set => SetDisplayField(ref _radioState, value);
    }

    public string RadioCapabilityNotice
    {
        get => _radioCapabilityNotice;
        private set => SetDisplayField(ref _radioCapabilityNotice, value);
    }

    public string AudioState
    {
        get => _audioState;
        private set => SetDisplayField(ref _audioState, value);
    }

    public string AudioLevel
    {
        get => _audioLevel;
        private set => SetField(ref _audioLevel, value);
    }

    public AgentAudioVisualizationFrame? AudioVisualizationFrame
    {
        get => _audioVisualizationFrame;
        private set => SetField(ref _audioVisualizationFrame, value);
    }

    public double AudioRmsPercent
    {
        get => _audioRmsPercent;
        private set => SetField(ref _audioRmsPercent, value);
    }

    public double AudioPeakPercent
    {
        get => _audioPeakPercent;
        private set => SetField(ref _audioPeakPercent, value);
    }

    public string OperatorCallsign
    {
        get => _operatorCallsign;
        private set
        {
            if (SetField(ref _operatorCallsign, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public bool HasConfiguredOperator => _hasConfiguredOperator;

    public string HardwareConfiguration
    {
        get => _hardwareConfiguration;
        private set => SetDisplayField(ref _hardwareConfiguration, value);
    }

    public string QsoLogSummary
    {
        get => _qsoLogSummary;
        private set => SetDisplayField(ref _qsoLogSummary, value);
    }

    public AgentRunMode SelectedRunMode
    {
        get => !HasControl && _observedOperatorActivity?.Presentation is { } observed
            ? observed.RunMode : _selectedRunMode;
        set
        {
            if (SupportsStationSession && !_applyingStationSession)
            {
                if (value != _selectedRunMode && CanChangeRunMode) _ = ChangeStationSessionModeAsync(value);
                OnPropertyChanged();
                return;
            }
            if (value != _selectedRunMode && (_cqRobotActive || _aiRobotActive))
            {
                _requestedRunMode = value;
                _activeRobotSessionControl?.RequestHandoff();
                StatusMessage = UiText.Get("QsoModeSwitchPending");
                OnPropertyChanged();
                return;
            }
            if (value != _selectedRunMode && !CanChangeRunMode)
            {
                StatusMessage =
                    UiText.Get("StopTheActiveOperationFirstItsOperatingModeIsFixedUntilCompletion");
                OnPropertyChanged();
                return;
            }

            if (!SetField(ref _selectedRunMode, value))
            {
                return;
            }

            OnPropertyChanged(nameof(RunModeTitle));
            OnPropertyChanged(nameof(IsSemiAutomaticMode));
            OnPropertyChanged(nameof(IsQsoRobotMode));
            OnPropertyChanged(nameof(IsAiRobotMode));
            OnPropertyChanged(nameof(IsAutomaticMode));
            OnPropertyChanged(nameof(TransmitState));
            OnPropertyChanged(nameof(MaximumTransmitPowerLevel));
            OnPropertyChanged(nameof(EffectiveTransmitWpm));
            OnPropertyChanged(nameof(CwStyleSummary));
            OnPropertyChanged(nameof(TransmitPowerLimitDisplay));
            OnPropertyChanged(nameof(TransmitPowerDisplay));
            OnPropertyChanged(nameof(TransmitPowerAllowedScaleWidth));
            OnPropertyChanged(nameof(TransmitPowerUnavailableScaleWidth));
            RaiseCommandStates();

            if (value == AgentRunMode.SemiAutomatic)
            {
                ResetAiPreviewSession();
                if (_qsoAssistant is null) InitializeQsoAssistant();
                CqRobotActivity = UiText.Get("SemiAutomaticUpper");
                CqRobotCurrentAction = UiText.Get("ListeningAndPreparingEditableSuggestions");
                CqRobotTransmitText = "—";
                CqRobotNextAction = UiText.Get("ReviewTheSuggestedReplyAndSelectSend");
                CqRobotPlan =
                    UiText.Get("SemiReplyPlan");
            }
            else if (value == AgentRunMode.AiRobot)
            {
                if (_qsoAssistant is null) InitializeQsoAssistant();
                CqRobotActivity = UiText.Get("AIREADY");
                CqRobotCurrentAction =
                    UiText.Get("CheckTheAIProviderAndBoundedSessionParameters");
                CqRobotTransmitText = "—";
                CqRobotNextAction =
                    UiText.Get("TakeControlAndSelectSTARTAIROBOT");
                CqRobotPlan =
                    UiText.Get("RXSelectCorrespondentAIReplyLocalPolicyTXRXSTOP");
                _ = ReloadAiConfigurationAsync();
            }
            else if (value == AgentRunMode.QsoRobot)
            {
                ResetAiPreviewSession();
                if (_qsoAssistant is null) InitializeQsoAssistant();
                CqRobotActivity = UiText.Get("QsoRobotReadyUpper");
                CqRobotCurrentAction = UiText.Get("SelectAStrategyAndCheckTheCQSchedule");
                CqRobotTransmitText = "—";
                CqRobotNextAction =
                    UiText.Get("TakeControlAndSelectSTARTQSOROBOT");
                CqRobotPlan =
                    UiText.Get("ListenAnswerAnotherCQOrSendYourCQSeriesListenAgainQSO");
            }
            else
            {
                ResetAiPreviewSession();
                if (_qsoAssistant is null) InitializeQsoAssistant();
                CqRobotActivity = UiText.Get("ManualModeUpper");
                CqRobotCurrentAction = UiText.Get("AutomaticCallsDisabled");
                CqRobotTransmitText = "—";
                CqRobotNextAction =
                    UiText.Get("StartReceiveOrSendManually");
                CqRobotPlan =
                    UiText.Get("EachTransmissionExplicit");
            }

            UpdateAutomationTimelineForMode();
            RestoreQsoPresentation();
            if (_qsoAssistant?.RemoteCallsign is not null && _qsoAssistant.Phase != QsoPhase.Completed && HasControl)
            {
                if (value == AgentRunMode.QsoRobot) _ = StartCqRobotAsync();
                else if (value == AgentRunMode.AiRobot) _ = StartAiRobotAsync();
            }
        }
    }

    public string RunModeTitle => SelectedRunMode switch
    {
        AgentRunMode.SemiAutomatic => UiText.Format(
            "SemiAutomaticModeLocation",
            _agentLocationLabel),
        AgentRunMode.QsoRobot =>
            UiText.Format("QsoRobotModeLocation", _agentLocationLabel),
        AgentRunMode.AiRobot =>
            UiText.Format("AiRobotModeLocation", _agentLocationLabel),
        _ => UiText.Format("ManualModeLocation", _agentLocationLabel)
    };

    public bool IsQsoRobotMode => SelectedRunMode == AgentRunMode.QsoRobot;

    public bool IsSemiAutomaticMode => SelectedRunMode == AgentRunMode.SemiAutomatic;

    public bool IsAiRobotMode => SelectedRunMode == AgentRunMode.AiRobot;

    public bool IsAutomaticMode =>
        SelectedRunMode is AgentRunMode.QsoRobot or AgentRunMode.AiRobot;

    private bool IsAutomaticTransmitMode =>
        SelectedRunMode is AgentRunMode.QsoRobot or AgentRunMode.AiRobot;

    private int GetProfileMaximumRfPowerLevel(string? bandName) =>
        bandName is not null && _maximumRfPowerLevelsByBand.TryGetValue(
            bandName,
            out int configured)
            ? configured
            : TransmitPowerLimitPolicy.DefaultMaximumRfPowerLevel;

    private void NotifyTransmitPowerLimitChanged()
    {
        OnPropertyChanged(nameof(MaximumTransmitPowerLevel));
        OnPropertyChanged(nameof(TransmitPowerLimitDisplay));
        OnPropertyChanged(nameof(TransmitPowerDisplay));
        OnPropertyChanged(nameof(TransmitPowerAllowedScaleWidth));
        OnPropertyChanged(nameof(TransmitPowerUnavailableScaleWidth));
        OnPropertyChanged(nameof(EffectiveTransmitPowerLevel));
    }

    public string QsoPhaseText
    {
        get => _qsoPhase;
        private set => SetDisplayField(ref _qsoPhase, value);
    }

    public string QsoRemoteCallsign
    {
        get => _qsoRemoteCallsign;
        private set => SetField(ref _qsoRemoteCallsign, value);
    }

    public string QsoExplanation
    {
        get => _qsoExplanation;
        private set => SetDisplayField(ref _qsoExplanation, value);
    }

    public bool HasAiRobotReadinessIssue
    {
        get => _hasAiRobotReadinessIssue;
        private set => SetField(ref _hasAiRobotReadinessIssue, value);
    }

    public string AiRobotReadinessMessage
    {
        get => _aiRobotReadinessMessage;
        private set => SetDisplayField(ref _aiRobotReadinessMessage, value);
    }

    public bool IsQsoCompletionVisible
    {
        get => _isQsoCompletionVisible;
        private set => SetField(ref _isQsoCompletionVisible, value);
    }

    public string QsoCompletionTitle
    {
        get => _qsoCompletionTitle;
        private set => SetDisplayField(ref _qsoCompletionTitle, value);
    }

    public string QsoCompletionDetail
    {
        get => _qsoCompletionDetail;
        private set => SetDisplayField(ref _qsoCompletionDetail, value);
    }

    public BandSelectionItem? SelectedBand
    {
        get => _selectedBand;
        set
        {
            BandSelectionItem? previous = _selectedBand;
            if (!SetField(ref _selectedBand, value) || value is null)
            {
                return;
            }

            if (_operatingPreferencesLoaded && !_applyingOperatingPreferences && previous is not null)
            {
                CaptureBandOperatingPreferences(previous.Name);
            }

            BandHint = value.CwRange;
            NotifyTransmitPowerLimitChanged();
            ApplyBandOperatingPreferences(value);
            TuningEdited();
            StatusMessage = _operatingPreferences.Bands.ContainsKey(value.Name)
                ? UiText.Format("BandRestored", value.Name)
                : UiText.Format("BandSuggested", value.Name);
            ScheduleOperatingPreferencesSave();
        }
    }

    public string BandHint
    {
        get => _bandHint;
        private set => SetDisplayField(ref _bandHint, value);
    }

    public string FrequencyText
    {
        get => _frequencyText;
        set
        {
            if (SetField(ref _frequencyText, value))
            {
                TuningEdited();
                ScheduleOperatingPreferencesSave();
            }
        }
    }

    public string SquelchText
    {
        get => _squelchText;
        set
        {
            if (SetField(ref _squelchText, value))
            {
                ScheduleOperatingPreferencesSave();
            }
        }
    }

    public AgentRadioMode SelectedMode
    {
        get => _selectedMode;
        set
        {
            if (SetField(ref _selectedMode, value))
            {
                TuningEdited();
                ScheduleOperatingPreferencesSave();
            }
        }
    }

    public string? LastConfirmedManualText { get; private set; }

    public string TransmitText
    {
        get => _transmitText;
        set
        {
            if (SetField(ref _transmitText, value))
            {
                if (!IsTransmitLiveActive) UpdateIdleTransmitVisualization();
                ScheduleServerDraftSave();
            }
        }
    }

    public string TransmitWpmText
    {
        get => _transmitWpmText;
        set
        {
            if (!SetField(ref _transmitWpmText, value))
            {
                return;
            }

            OnPropertyChanged(nameof(TransmitWpmSliderValue));
            OnPropertyChanged(nameof(TransmitWpmDisplay));
            OnPropertyChanged(nameof(TransmitWpmLevelDisplay));
            OnPropertyChanged(nameof(CwTimingStyleDisplay));
            OnPropertyChanged(nameof(EffectiveTransmitWpm));
            OnPropertyChanged(nameof(CwStyleSummary));
            if (!IsTransmitLiveActive)
            {
                UpdateIdleTransmitVisualization();
            }
        }
    }

    public double TransmitWpmSliderValue
    {
        get => int.TryParse(
            TransmitWpmText,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int value) ? value : 20;
        set => TransmitWpmText = ((int)Math.Round(value, MidpointRounding.AwayFromZero))
            .ToString(CultureInfo.InvariantCulture);
    }

    public int EffectiveTransmitWpm => (int)Math.Round(TransmitWpmSliderValue);

    public string CwStyleSummary
    {
        get
        {
            int preferred = (int)Math.Round(TransmitWpmSliderValue);
            string rhythm = UseHumanizedCwTiming
                ? _supportsHumanizedCwTiming
                    ? UiText.Get("HumanKeying")
                    : UiText.Get("HumanKeyingUnavailable")
                : UiText.Get("EvenRhythm");
            return $"{preferred} WPM · {rhythm}";
        }
    }

    public string TransmitWpmDisplay =>
        UiText.Format("SpeedWpm", Math.Round(TransmitWpmSliderValue));

    public string TransmitWpmLevelDisplay =>
        UiText.Format(
            "SpeedGuide",
            UiText.DescribeCwSpeed(ParseTransmitWpmForVisualization()));

    public bool UseHumanizedCwTiming
    {
        get => _useHumanizedCwTiming;
        set
        {
            if (!SetField(ref _useHumanizedCwTiming, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CwTimingStyleDisplay));
            OnPropertyChanged(nameof(CwStyleSummary));
            OnPropertyChanged(nameof(EffectiveUseHumanizedCwTiming));
            if (!IsTransmitLiveActive)
            {
                UpdateIdleTransmitVisualization();
            }
        }
    }

    public bool CanEditCwTimingStyle => CanEditTransmitSettings && _supportsHumanizedCwTiming;

    public bool EffectiveUseHumanizedCwTiming =>
        UseHumanizedCwTiming && _supportsHumanizedCwTiming;

    public string CwTimingStyleDisplay => !_supportsHumanizedCwTiming
        ? UiText.Get("HumanKeyingRequiresMatchingAgent")
        : UseHumanizedCwTiming
        ? UiText.Format(
            "HumanKeyingDescription",
            UiText.DescribeCwHumanization(ParseTransmitWpmForVisualization()))
        : UiText.Get("EvenRhythmDescription");

    public string TransmitPowerText
    {
        get => _transmitPowerText;
        set
        {
            if (SetField(ref _transmitPowerText, value))
            {
                OnPropertyChanged(nameof(TransmitPowerSliderValue));
                OnPropertyChanged(nameof(TransmitPowerDisplay));
                OnPropertyChanged(nameof(EffectiveTransmitPowerLevel));
                ScheduleOperatingPreferencesSave();
            }
        }
    }

    public double TransmitPowerSliderValue
    {
        get => int.TryParse(
            TransmitPowerText,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int value) ? value : AgentProtocol.DefaultRfPowerLevel;
        set
        {
            int requested = (int)Math.Round(value, MidpointRounding.AwayFromZero);
            int allowed = Math.Clamp(
                requested,
                0,
                GetProfileMaximumRfPowerLevel(SelectedBand?.Name));
            TransmitPowerText = allowed.ToString(CultureInfo.InvariantCulture);
        }
    }

    public int MaximumTransmitPowerLevel =>
        GetProfileMaximumRfPowerLevel(SelectedBand?.Name);

    public int EffectiveTransmitPowerLevel => Math.Min(
        (int)Math.Round(TransmitPowerSliderValue),
        MaximumTransmitPowerLevel);

    public string TransmitPowerDisplay
    {
        get
        {
            int level = (int)Math.Round(TransmitPowerSliderValue);
            int percent = (int)Math.Round(
                level * 100d / 255d,
                MidpointRounding.AwayFromZero);
            int effective = EffectiveTransmitPowerLevel;
            if (effective == level)
            {
                return UiText.Format("TransmitPowerFullScale", percent, level);
            }

            int effectivePercent = (int)Math.Round(
                effective * 100d / 255d,
                MidpointRounding.AwayFromZero);
            return UiText.Format(
                "TransmitPowerLimited",
                percent,
                effectivePercent,
                effective);
        }
    }

    public string TransmitPowerLimitDisplay
    {
        get
        {
            int percent = (int)Math.Round(
                MaximumTransmitPowerLevel * 100d / 255d,
                MidpointRounding.AwayFromZero);
            return UiText.Format("TransmitPowerProfileLimit", percent);
        }
    }

    public GridLength TransmitPowerAllowedScaleWidth =>
        new(MaximumTransmitPowerLevel, GridUnitType.Star);

    public GridLength TransmitPowerUnavailableScaleWidth =>
        new(255 - MaximumTransmitPowerLevel, GridUnitType.Star);

    public string TransmitState
    {
        get => _transmitState == UiText.Get("ManualSendHint") && IsAutomaticMode
            ? UiText.Get("RobotTxSessionConfirmation") : _transmitState;
        private set => SetDisplayField(ref _transmitState, value);
    }

    public string TransmitLiveState
    {
        get => _transmitLiveState;
        private set => SetDisplayField(ref _transmitLiveState, value);
    }

    public string TransmitTextCompleted
    {
        get => _transmitTextCompleted;
        private set => SetField(ref _transmitTextCompleted, value);
    }

    public string TransmitTextCurrent
    {
        get => _transmitTextCurrent;
        private set => SetField(ref _transmitTextCurrent, value);
    }

    public string TransmitTextPending
    {
        get => _transmitTextPending;
        private set => SetField(ref _transmitTextPending, value);
    }

    public string TransmitMorseCompleted
    {
        get => _transmitMorseCompleted;
        private set => SetField(ref _transmitMorseCompleted, value);
    }

    public string TransmitMorseCurrent
    {
        get => _transmitMorseCurrent;
        private set => SetField(ref _transmitMorseCurrent, value);
    }

    public string TransmitMorsePending
    {
        get => _transmitMorsePending;
        private set => SetField(ref _transmitMorsePending, value);
    }

    public string TransmitProgressTime
    {
        get => _transmitProgressTime;
        private set => SetDisplayField(ref _transmitProgressTime, value);
    }

    public double TransmitProgressPercent
    {
        get => _transmitProgressPercent;
        private set => SetField(ref _transmitProgressPercent, value);
    }

    public bool IsTransmitLiveActive
    {
        get => _isTransmitLiveActive;
        private set => SetField(ref _isTransmitLiveActive, value);
    }

    public string QsoRobotState
    {
        get => _qsoRobotState;
        private set => SetDisplayField(ref _qsoRobotState, value);
    }

    public string CqMaximumCallsText
    {
        get => _cqMaximumCallsText;
        set => SetField(ref _cqMaximumCallsText, value);
    }

    public string CqQuietSecondsText
    {
        get => _cqQuietSecondsText;
        set => SetField(ref _cqQuietSecondsText, value);
    }

    public string CqReplySecondsText
    {
        get => _cqReplySecondsText;
        set => SetField(ref _cqReplySecondsText, value);
    }

    public string CqCycleSecondsText
    {
        get => _cqCycleSecondsText;
        set => SetField(ref _cqCycleSecondsText, value);
    }

    public string CqSessionSecondsText
    {
        get => _cqSessionSecondsText;
        set => SetField(ref _cqSessionSecondsText, value);
    }

    public string AiRobotRemoteCallsignText
    {
        get => _aiRobotRemoteCallsignText;
        set => SetField(ref _aiRobotRemoteCallsignText, value);
    }

    public string AiRobotSessionSecondsText
    {
        get => _aiRobotSessionSecondsText;
        set => SetField(ref _aiRobotSessionSecondsText, value);
    }

    public string AiRobotMaximumMessagesText
    {
        get => _aiRobotMaximumMessagesText;
        set => SetField(ref _aiRobotMaximumMessagesText, value);
    }

    public string AiRobotMaximumCqCallsText
    {
        get => _aiRobotMaximumCqCallsText;
        set => SetField(ref _aiRobotMaximumCqCallsText, value);
    }

    public string AiRobotQuietSecondsText
    {
        get => _aiRobotQuietSecondsText;
        set => SetField(ref _aiRobotQuietSecondsText, value);
    }

    public string AiRobotReplySecondsText
    {
        get => _aiRobotReplySecondsText;
        set => SetField(ref _aiRobotReplySecondsText, value);
    }

    public string AiRobotCycleSecondsText
    {
        get => _aiRobotCycleSecondsText;
        set => SetField(ref _aiRobotCycleSecondsText, value);
    }

    public QsoRobotStrategySelectionItem SelectedAiRobotStrategy
    {
        get => _selectedAiRobotStrategy;
        set
        {
            if (value is not null && SetField(ref _selectedAiRobotStrategy, value))
            {
                OnPropertyChanged(nameof(AreAiCqScheduleSettingsEnabled));
            }
        }
    }

    public bool AreAiCqScheduleSettingsEnabled => SelectedAiRobotStrategy.InitiateCq;

    public QsoRobotStrategySelectionItem SelectedQsoRobotStrategy
    {
        get => _selectedQsoRobotStrategy;
        set
        {
            if (value is not null && SetField(ref _selectedQsoRobotStrategy, value))
            {
                OnPropertyChanged(nameof(AreCqScheduleSettingsEnabled));
                if (SelectedRunMode == AgentRunMode.QsoRobot && !_cqRobotActive)
                {
                    _cqRobotInitiateCq = value.InitiateCq;
                    ApplyQsoRobotTimeline();
                    RefreshQsoTimeline();
                }
            }
        }
    }

    public bool AreCqScheduleSettingsEnabled => SelectedQsoRobotStrategy.InitiateCq;

    public string CqRobotActivity
    {
        get => _cqRobotActivity;
        private set => SetDisplayField(ref _cqRobotActivity, value);
    }

    public string CqRobotCurrentAction
    {
        get => _cqRobotCurrentAction;
        private set => SetDisplayField(ref _cqRobotCurrentAction, value);
    }

    public string CqRobotTransmitText
    {
        get => _cqRobotTransmitText;
        private set => SetField(ref _cqRobotTransmitText, value);
    }

    public string CqRobotNextAction
    {
        get => _cqRobotNextAction;
        private set => SetDisplayField(ref _cqRobotNextAction, value);
    }

    public string CqRobotPlan
    {
        get => _cqRobotPlan;
        private set => SetDisplayField(ref _cqRobotPlan, value);
    }

    public string AutomationCurrentTitle
    {
        get => _automationCurrentTitle;
        private set => SetDisplayField(ref _automationCurrentTitle, value);
    }

    public string AutomationCurrentDetail
    {
        get => _automationCurrentDetail;
        private set => SetDisplayField(ref _automationCurrentDetail, value);
    }

    public string AutomationCurrentTiming
    {
        get => _automationCurrentTiming;
        private set => SetDisplayField(ref _automationCurrentTiming, value);
    }

    public double AutomationCurrentProgressPercent
    {
        get => _automationCurrentProgressPercent;
        private set => SetField(ref _automationCurrentProgressPercent, value);
    }

    public string AutomationNextTitle
    {
        get => _automationNextTitle;
        private set => SetDisplayField(ref _automationNextTitle, value);
    }

    public string AutomationNextDetail
    {
        get => _automationNextDetail;
        private set => SetDisplayField(ref _automationNextDetail, value);
    }

    public string AutomationNextTiming
    {
        get => _automationNextTiming;
        private set => SetDisplayField(ref _automationNextTiming, value);
    }

    public string AutomationFollowingTitle
    {
        get => _automationFollowingTitle;
        private set => SetDisplayField(ref _automationFollowingTitle, value);
    }

    public string AutomationFollowingDetail
    {
        get => _automationFollowingDetail;
        private set => SetDisplayField(ref _automationFollowingDetail, value);
    }

    public string AutomationFollowingTiming
    {
        get => _automationFollowingTiming;
        private set => SetDisplayField(ref _automationFollowingTiming, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetDisplayField(ref _statusMessage, value);
    }

    public string ControlState
    {
        get => _controlState;
        private set => SetDisplayField(ref _controlState, value);
    }

    public string EmergencyStopButtonText
    {
        get => _emergencyStopButtonText;
        private set => SetDisplayField(ref _emergencyStopButtonText, value);
    }

    public bool HasControl
    {
        get => _hasControl;
        private set
        {
            if (SetField(ref _hasControl, value))
            {
                OnPropertyChanged(nameof(StationReadinessSummary));
                RaiseCommandStates();
            }
        }
    }

    internal string? ControlLeaseToken => _controlLeaseToken;

    internal void SetReadOnlyObserver(bool readOnly)
    {
        _readOnlyObserver = readOnly;
        NotifyObservedModeChanged();
        RaiseCommandStates();
    }

    public bool IsAgentOnline
    {
        get => _isAgentOnline;
        private set
        {
            if (SetField(ref _isAgentOnline, value))
            {
                if (!value)
                {
                    ClearObservedOperatorActivity();
                    ClearStationTuning();
                    IsListening = false;
                    AudioVisualizationFrame = null;
                    AudioRmsPercent = 0;
                    AudioPeakPercent = 0;
                    AudioLevel = UiText.Get("Level");
                }
                OnPropertyChanged(nameof(ConnectionSummary));
                OnPropertyChanged(nameof(StationReadinessSummary));
                RaiseCommandStates();
            }
        }
    }

    public bool IsSimulationAgent
    {
        get => _isSimulationAgent;
        private set => SetField(ref _isSimulationAgent, value);
    }

    public string ConnectionSummary => UiText.Get(IsAgentOnline ? "StationConnected" : "StationDisconnected");

    public string StationReadinessSummary => !IsAgentOnline ? UiText.Get("QsoDisconnectedDetail") :
        ReceiveControlBusy ? ReceiveBlockReason : IsListening ? AudioState :
        _readOnlyObserver ? UiText.Get("ObserverReadOnlyDetail") :
        UiText.Get(HasControl ? "QsoReceiveOffOperator" : "QsoReceiveOffObserver");

    public bool IsListening
    {
        get => _isListening;
        private set
        {
            if (SetField(ref _isListening, value))
            {
                OnPropertyChanged(nameof(StartListeningButtonText));
                OnPropertyChanged(nameof(StationReadinessSummary));
            }
        }
    }

    public string StartListeningButtonText => IsListening
        ? UiText.Get("ApplyAndContinueReceive")
        : UiText.Get("StartReceive");

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanEditTransmitSettings));
                OnPropertyChanged(nameof(CanEditCwTimingStyle));
                OnPropertyChanged(nameof(CanChangeRunMode));
                RaiseCommandStates();
            }
        }
    }

    public bool CanEditTransmitSettings => !IsBusy && (SupportsStationSession
        ? HasControl && _stationSessionAvailable && !ServerAutomationActive
        : HasControl || _observedOperatorActivity is null);

    public bool CanChangeRunMode => !_readOnlyObserver && (SupportsStationSession
        ? _stationSessionAvailable && _operatorCredentialAllowed && (HasControl || ServerAutomationActive)
        : HasControl || _observedOperatorActivity is null) &&
        (!IsBusy || _cqRobotActive || _aiRobotActive);

    public bool IsAiRobotSessionReady =>
        _aiRobotActive &&
        !string.Equals(_cqRobotStageCode, "starting", StringComparison.Ordinal);

    private async Task LoadOperatingPreferencesAsync()
    {
        if (_operatingPreferencesLoaded)
        {
            return;
        }

        if (_operatingPreferencesStore is null)
        {
            _operatingPreferencesLoaded = true;
            return;
        }

        try
        {
            _operatingPreferences = await _operatingPreferencesStore
                .LoadAsync(_lifetimeToken)
                .ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or
            UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            _diagnosticLog?.Invoke(
                $"Band operating preferences were not loaded: {exception.Message}");
            _operatingPreferences = new DesktopOperatingPreferences();
        }

        _operatingPreferencesLoaded = true;
        _applyingOperatingPreferences = true;
        try
        {
            DesktopCwStylePreferences cwStyle = new(
                _operatingPreferences.WordsPerMinute,
                _operatingPreferences.UseHumanizedCwTiming);
            if (_cwStylePreferencesStore is not null)
            {
                try
                {
                    DesktopCwStylePreferences? stored = await _cwStylePreferencesStore
                        .LoadAsync(_lifetimeToken)
                        .ConfigureAwait(true);
                    if (stored is null)
                    {
                        await _cwStylePreferencesStore.SaveAsync(cwStyle, _lifetimeToken)
                            .ConfigureAwait(true);
                    }
                    else
                    {
                        cwStyle = stored;
                    }
                }
                catch (Exception exception) when (exception is IOException or
                    UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    _diagnosticLog?.Invoke(
                        $"CW style settings were not loaded: {exception.Message}");
                }
            }

            TransmitWpmText = cwStyle.WordsPerMinute
                .ToString(CultureInfo.InvariantCulture);
            UseHumanizedCwTiming = cwStyle.UseHumanizedTiming;
            BandSelectionItem selected = AvailableBands.FirstOrDefault(
                    band => string.Equals(
                        band.Name,
                        _operatingPreferences.LastBandName,
                        StringComparison.OrdinalIgnoreCase)) ??
                AvailableBands.First(static band => band.Name == "2 m");
            _selectedBand = selected;
            OnPropertyChanged(nameof(SelectedBand));
            BandHint = selected.CwRange;
            ApplyBandOperatingPreferences(selected);
        }
        finally
        {
            _applyingOperatingPreferences = false;
        }
    }

    public async Task ReloadOperatingPreferencesAsync()
    {
        _operatingPreferencesLoaded = false;
        await LoadOperatingPreferencesAsync().ConfigureAwait(true);
    }

    public async Task ReloadCwStylePreferencesAsync()
    {
        if (_cwStylePreferencesStore is null)
        {
            return;
        }

        DesktopCwStylePreferences? stored;
        try
        {
            stored = await _cwStylePreferencesStore
                .LoadAsync(_lifetimeToken)
                .ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or
            UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            _diagnosticLog?.Invoke(
                $"CW style settings were not reloaded: {exception.Message}");
            return;
        }
        if (stored is null)
        {
            return;
        }

        _applyingOperatingPreferences = true;
        try
        {
            TransmitWpmText = stored.WordsPerMinute.ToString(CultureInfo.InvariantCulture);
            UseHumanizedCwTiming = stored.UseHumanizedTiming;
        }
        finally
        {
            _applyingOperatingPreferences = false;
        }
    }

    private void ApplyBandOperatingPreferences(BandSelectionItem band)
    {
        bool restoring = _operatingPreferences.Bands.TryGetValue(
                band.Name,
                out DesktopBandOperatingPreferences? saved) &&
            band.Recommendation.Contains(new RadioFrequency(saved.FrequencyHz));
        saved ??= new DesktopBandOperatingPreferences(
            band.SuggestedFrequencyHz,
            RadioMode.Cw,
            SquelchLevel: 0,
            RfPowerLevel: AgentProtocol.DefaultRfPowerLevel);

        bool wasApplying = _applyingOperatingPreferences;
        _applyingOperatingPreferences = true;
        try
        {
            FrequencyText = (restoring ? saved.FrequencyHz : band.SuggestedFrequencyHz)
                .ToString(CultureInfo.InvariantCulture);
            SelectedMode = restoring ? (AgentRadioMode)saved.Mode : AgentRadioMode.Cw;
            SquelchText = (restoring ? saved.SquelchLevel : 0)
                .ToString(CultureInfo.InvariantCulture);
            TransmitPowerText = (restoring
                    ? saved.RfPowerLevel
                    : Math.Min(
                        AgentProtocol.DefaultRfPowerLevel,
                        GetProfileMaximumRfPowerLevel(band.Name)))
                .ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _applyingOperatingPreferences = wasApplying;
        }
    }

    private void CaptureBandOperatingPreferences(string bandName)
    {
        if (!long.TryParse(FrequencyText, NumberStyles.None, CultureInfo.InvariantCulture,
                out long frequencyHz) ||
            !int.TryParse(SquelchText, NumberStyles.None, CultureInfo.InvariantCulture,
                out int squelch) ||
            !int.TryParse(TransmitPowerText, NumberStyles.None, CultureInfo.InvariantCulture,
                out int power) ||
            frequencyHz is < 100_000 or > 500_000_000 ||
            squelch is < 0 or > 255 ||
            power is < 0 or > TransmitPowerLimitPolicy.FullScaleRfPowerLevel)
        {
            return;
        }

        Dictionary<string, DesktopBandOperatingPreferences> bands = new(
            _operatingPreferences.Bands,
            StringComparer.OrdinalIgnoreCase)
        {
            [bandName] = new DesktopBandOperatingPreferences(
                frequencyHz,
                (RadioMode)SelectedMode,
                squelch,
                power)
        };
        _operatingPreferences = _operatingPreferences with { Bands = bands };
    }

    private DesktopOperatingPreferences CaptureOperatingPreferences()
    {
        if (SelectedBand is not null)
        {
            CaptureBandOperatingPreferences(SelectedBand.Name);
        }

        _operatingPreferences = _operatingPreferences with
        {
            LastBandName = SelectedBand?.Name ?? _operatingPreferences.LastBandName
        };
        return _operatingPreferences with
        {
            Bands = new Dictionary<string, DesktopBandOperatingPreferences>(
                _operatingPreferences.Bands,
                StringComparer.OrdinalIgnoreCase)
        };
    }

    private void ScheduleOperatingPreferencesSave()
    {
        if (!_operatingPreferencesLoaded || _applyingOperatingPreferences ||
            _operatingPreferencesStore is null || _disposed)
        {
            return;
        }

        DesktopOperatingPreferences snapshot = CaptureOperatingPreferences();
        _operatingPreferencesSaveDelay?.Cancel();
        _operatingPreferencesSaveDelay?.Dispose();
        _operatingPreferencesSaveDelay = new CancellationTokenSource();
        _ = SaveOperatingPreferencesAfterDelayAsync(
            snapshot,
            _operatingPreferencesSaveDelay.Token);
    }

    private async Task SaveOperatingPreferencesAfterDelayAsync(
        DesktopOperatingPreferences snapshot,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken)
                .ConfigureAwait(false);
            await _operatingPreferencesStore!.SaveAsync(snapshot, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _diagnosticLog?.Invoke(
                $"Band operating preferences were not saved: {exception.Message}");
        }
    }

    internal void PrepareConnectedPreferences(DesktopOperatingPreferencesStore store)
    {
        if (_initializationTask is not null || _operatingPreferencesLoaded)
            throw new InvalidOperationException("Station preferences are already initialized.");
        _operatingPreferencesStore = store;
    }

    internal void ShowPendingConnection(bool connecting, string message)
    {
        IsAgentOnline = false;
        AgentState = UiText.Get(connecting ? "Connecting" : "NotConnected");
        StatusMessage = message;
    }

    public Task InitializeAsync()
    {
        lock (_lifecycleSync)
        {
            if (_disposed || _closeRequested)
            {
                return Task.CompletedTask;
            }

            if (_initializationTask is { IsFaulted: true }) _initializationTask = null;
            return _initializationTask ??= InitializeCoreAsync();
        }
    }

    internal OperatorActivity CaptureOperatorActivity() => new(TransmitText, QsoPhaseText, QsoExplanation,
        CqRobotNextAction, QsoRemoteCallsign, IsTransmitLiveActive, ParseTransmitWpmForVisualization(),
        Presentation: new(SelectedRunMode, QsoTimelineTitle,
            QsoTimelineRows.Select(row => new OperatorQsoTimelineRow(row.Label, row.Text, row.Color)).ToArray(),
            IsQsoCompletionVisible, QsoCompletionTitle, QsoCompletionDetail,
            new(TransmitState, TransmitLiveState, TransmitTextCompleted, TransmitTextCurrent,
                TransmitTextPending, TransmitMorseCompleted, TransmitMorseCurrent, TransmitMorsePending,
                TransmitProgressTime, TransmitProgressPercent),
            new(AutomationCurrentTitle, AutomationCurrentDetail, AutomationCurrentTiming,
                AutomationCurrentProgressPercent, AutomationNextTitle, AutomationNextDetail,
                AutomationNextTiming, AutomationFollowingTitle, AutomationFollowingDetail, AutomationFollowingTiming),
            TrafficMessages.Take(100).Select(item => new OperatorTrafficSummary(item.Timestamp, item.IsReceived,
                item.Text, item.Details, item.WordsPerMinute, item.FrequencyHz)).ToArray()));

    internal void ObserveOperatorActivity(OperatorActivity activity)
    {
        if (SupportsStationSession) return;
        if (HasControl) return;
        if (_observedOperatorActivity is null)
        {
            _draftBeforeObservation = TransmitText;
            _completionBeforeObservation = (IsQsoCompletionVisible, QsoCompletionTitle, QsoCompletionDetail);
        }
        _observedOperatorActivity = activity;
        TransmitText = activity.DraftText;
        QsoPhaseText = activity.QsoPhase;
        QsoExplanation = activity.Explanation;
        CqRobotNextAction = activity.NextAction;
        QsoRemoteCallsign = activity.Correspondent;
        if (activity.Presentation is { } presentation)
        {
            if (presentation.Traffic is { } traffic)
            {
                OperatorTrafficItem[] items = traffic.Take(100).Select(item => new OperatorTrafficItem(
                    item.Timestamp, item.IsReceived ? OperatorTrafficDirection.Received : OperatorTrafficDirection.Transmitted,
                    item.Text, item.Details, item.WordsPerMinute, item.FrequencyHz)).ToArray();
                if (!TrafficMessages.SequenceEqual(items))
                {
                    TrafficMessages.Clear();
                    foreach (OperatorTrafficItem item in items) TrafficMessages.Add(item);
                }
            }
            NotifyObservedModeChanged();
            IsQsoCompletionVisible = presentation.IsCompleted;
            QsoCompletionTitle = presentation.CompletionTitle;
            QsoCompletionDetail = presentation.CompletionDetail;
            IsTransmitLiveActive = activity.IsTransmitting;
            var tx = presentation.Transmission;
            TransmitState = tx.State;
            TransmitLiveState = tx.LiveState;
            TransmitTextCompleted = tx.TextCompleted;
            TransmitTextCurrent = tx.TextCurrent;
            TransmitTextPending = tx.TextPending;
            TransmitMorseCompleted = tx.MorseCompleted;
            TransmitMorseCurrent = tx.MorseCurrent;
            TransmitMorsePending = tx.MorsePending;
            TransmitProgressTime = tx.ProgressTime;
            TransmitProgressPercent = tx.ProgressPercent;
            var auto = presentation.Automation;
            ApplyAutomationTimeline(new(auto.CurrentTitle, auto.CurrentDetail, auto.CurrentTiming,
                auto.CurrentProgressPercent, auto.NextTitle, auto.NextDetail, auto.NextTiming,
                auto.FollowingTitle, auto.FollowingDetail, auto.FollowingTiming));
        }
        RefreshQsoTimeline();
    }

    internal void ClearObservedOperatorActivity()
    {
        if (SupportsStationSession) { _observedOperatorActivity = null; return; }
        if (_observedOperatorActivity is null) return;
        _observedOperatorActivity = null;
        IsTransmitLiveActive = false;
        TransmitText = _draftBeforeObservation ?? string.Empty;
        _draftBeforeObservation = null;
        HideQsoCompletion();
        if (_qsoAssistant is null) InitializeQsoAssistant();
        RestoreQsoPresentation();
        if (_completionBeforeObservation is { } completion)
        {
            IsQsoCompletionVisible = completion.Visible;
            QsoCompletionTitle = completion.Title;
            QsoCompletionDetail = completion.Detail;
            _completionBeforeObservation = null;
        }
        NotifyObservedModeChanged();
        UpdateIdleTransmitVisualization();
        UpdateAutomationTimelineForMode();
        RefreshQsoTimeline();
    }

    private void NotifyObservedModeChanged()
    {
        OnPropertyChanged(nameof(SelectedRunMode));
        OnPropertyChanged(nameof(RunModeTitle));
        OnPropertyChanged(nameof(IsSemiAutomaticMode));
        OnPropertyChanged(nameof(IsQsoRobotMode));
        OnPropertyChanged(nameof(IsAiRobotMode));
        OnPropertyChanged(nameof(IsAutomaticMode));
        OnPropertyChanged(nameof(CanChangeRunMode));
        OnPropertyChanged(nameof(CanEditTransmitSettings));
        OnPropertyChanged(nameof(CanEditCwTimingStyle));
        RaiseCommandStates();
    }

    private async Task InitializeCoreAsync()
    {
        await LoadConnectionDraftAsync().ConfigureAwait(true);
        await LoadOperatingPreferencesAsync().ConfigureAwait(true);
        if (_lifetimeToken.IsCancellationRequested)
        {
            return;
        }

        await RefreshAsync().ConfigureAwait(true);
        if (_lifetimeToken.IsCancellationRequested)
        {
            return;
        }

        lock (_lifecycleSync)
        {
            if (_disposed || _closeRequested || _lifetimeToken.IsCancellationRequested)
            {
                return;
            }

            _watchTask ??= WatchEventsAsync(_lifetimeToken);
        }
    }

    public async Task TakeControlAsync() => await RunUiOperationAsync(
        UiText.Get("AcquiringControl"),
        async () =>
        {
            if (_readOnlyObserver) throw new InvalidOperationException(UiText.Get("ObserverReadOnlyDetail"));
            if (SupportsStationSession && ServerAutomationActive)
            {
                await EnsureStationSessionControlAsync().ConfigureAwait(true);
                return;
            }
            if (_observedLease is { } owner)
            {
                OperatorHandoffTicket ticket = await _agent.RequestOperatorHandoffAsync(
                        new RequestOperatorHandoffRequest(
                            _controlClientName,
                            DesktopLeaseDurationSeconds),
                        _lifetimeToken)
                    .ConfigureAwait(true);
                _handoffClaimToken = ticket.ClaimToken;
                ControlState = UiText.Format(
                    "ControlHandoffAwaitingReply",
                    UiText.DescribeClientName(owner.ClientName));
                StatusMessage = UiText.Format("HandoffWaitingForOwner", UiText.DescribeClientName(owner.ClientName));
                AddTimeline(UiText.Format(
                    "ControlHandoffRequested",
                    UiText.DescribeClientName(owner.ClientName),
                    ticket.Handoff.ExpiresAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture)));
                _handoffClaimTask = WaitForHandoffClaimAsync(
                    ticket.ClaimToken,
                    _lifetimeToken);
                RaiseCommandStates();
                return;
            }

            OperatorLeaseResponse lease = await _agent.AcquireLeaseAsync(
                    new AcquireOperatorLeaseRequest(
                        _controlClientName,
                        DesktopLeaseDurationSeconds),
                    _lifetimeToken)
                .ConfigureAwait(true);
            ApplyOwnedLease(lease);
            int generation = ++_controlLeaseGeneration;
            _leaseRenewTask = RenewControlLeaseAsync(generation, _lifetimeToken);
            ApplyStatus(await _agent.GetStatusAsync(_lifetimeToken).ConfigureAwait(true));
            AddTimeline(UiText.Format(
                "ControlAcquiredUntil",
                lease.ExpiresAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture)));
        }).ConfigureAwait(true);

    public async Task ReleaseControlAsync() => await RunUiOperationAsync(
        UiText.Get("ReleasingControl"),
        async () =>
        {
            await ReleaseControlLeaseCoreAsync(_lifetimeToken).ConfigureAwait(true);
            ApplyStatus(await _agent.GetStatusAsync(_lifetimeToken).ConfigureAwait(true));
            AddTimeline(UiText.Get("ControlReleasedDesktopContinuesObserving"));
        }).ConfigureAwait(true);

    public async Task ReloadAiConfigurationAsync()
    {
        if (SupportsStationSession)
        {
            await RefreshServerAiReadinessAsync().ConfigureAwait(true);
            return;
        }
        if (_disposed)
        {
            return;
        }

        try
        {
            _aiSettings = await _aiSettingsStore.LoadAsync(_lifetimeToken)
                .ConfigureAwait(true);
            ResetAiPreviewSession();
            if (SelectedRunMode != AgentRunMode.AiRobot)
            {
                return;
            }
            if (_cqRobotActive || _aiRobotActive)
            {
                return;
            }

            AiProviderDescriptor descriptor = AiProviderCatalog.GetRequired(
                _aiSettings.ProviderId);
            string? readinessIssue = ValidateAiRobotConfiguration(descriptor);
            if (readinessIssue is not null)
            {
                SetAiRobotReadinessIssue(readinessIssue);
                QsoPhaseText = UiText.Get("AiRobotConfigurationRequired");
                QsoExplanation = readinessIssue;
                return;
            }

            SetAiRobotReadinessIssue(null);
            if (descriptor.Protocol != AiProviderProtocol.Offline &&
                !_aiSettings.PreviewEnabled)
            {
                QsoPhaseText = UiText.Get("AiPreviewBlocked");
                QsoExplanation =
                    UiText.Get("SendingAddressedCWTextToTheAIProviderIsNotAllowedIn");
                return;
            }

            QsoPhaseText = UiText.Get("AiPreviewWaiting");
            QsoExplanation = descriptor.Protocol == AiProviderProtocol.Offline
                ? UiText.Get("OfflineProviderReadyAutomaticExchangeStartsOnlyAfterAIRobotIsStarted")
                : UiText.Format("AiProviderReady", descriptor.DisplayName);
        }
        catch (Exception exception) when (exception is InvalidDataException or
            InvalidOperationException or ArgumentException or IOException)
        {
            SetAiRobotReadinessIssue(UiText.DescribeFailure(exception));
            QsoPhaseText = UiText.Get("AiPreviewUnavailable");
            QsoExplanation = UiText.DescribeFailure(exception);
        }
    }

    private string? ValidateAiRobotConfiguration(AiProviderDescriptor descriptor)
    {
        if (!_aiSettings.Enabled)
        {
            return UiText.Get("EnableAIRobotInAISettingsFirst");
        }

        if (descriptor.Protocol != AiProviderProtocol.Offline &&
            !_aiSettings.PreviewEnabled)
        {
            return UiText.Get("AllowAddressedCWTextToBeSentToTheSelectedAIProvider");
        }

        if (descriptor.Protocol != AiProviderProtocol.Offline &&
            string.IsNullOrWhiteSpace(_aiSettings.Model))
        {
            return UiText.Get("AiRobotModelMissing");
        }

        if (descriptor.RequiresCredential)
        {
            string expectedCredentialId = WindowsCredentialManagerAiStore.BuildCredentialId(
                _aiSettings.ProviderId);
            if (_aiSettings.CredentialId is null ||
                !_aiSettings.CredentialId.Equals(
                    expectedCredentialId,
                    StringComparison.Ordinal) ||
                !_aiCredentialStore.Exists(expectedCredentialId))
            {
                return UiText.Get("AiRobotCredentialMissing");
            }
        }

        if (descriptor.Protocol != AiProviderProtocol.Offline &&
            descriptor.DefaultEndpoint is null &&
            string.IsNullOrWhiteSpace(_aiSettings.Endpoint))
        {
            return UiText.Get("AiRobotEndpointMissing");
        }

        return null;
    }

    private void SetAiRobotReadinessIssue(string? message)
    {
        AiRobotReadinessMessage = message ?? string.Empty;
        HasAiRobotReadinessIssue = !string.IsNullOrWhiteSpace(message);
    }

    public async Task RefreshAsync() => await RunUiOperationAsync(
        UiText.Get("RefreshingAgentStatus"),
        async () =>
        {
            AgentHealthResponse health = await _agent.GetHealthAsync(_lifetimeToken)
                .ConfigureAwait(true);
            DetectStationSession(health);
            AgentStatusResponse status = await _agent.GetStatusAsync(_lifetimeToken)
                .ConfigureAwait(true);
            AgentSettingsResponse settings = await _agent.GetSettingsAsync(_lifetimeToken)
                .ConfigureAwait(true);
            QsoRobotArmStatus robotArm = await _agent.GetQsoRobotArmStatusAsync(_lifetimeToken)
                .ConfigureAwait(true);
            HashSet<string> logbookKeysBeforeRequest = new(
                _knownLogbookKeys,
                StringComparer.Ordinal);
            AgentLogbookResponse logbook = await _agent.GetLogbookAsync(
                    limit: 500,
                    _lifetimeToken)
                .ConfigureAwait(true);
            _operatorCredentialAllowed = string.Equals(health.AccessRole, "Operator", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(health.AccessRole, "Robot", StringComparison.OrdinalIgnoreCase);
            _robotCredentialAllowed = string.Equals(
                health.AccessRole,
                "Robot",
                StringComparison.OrdinalIgnoreCase);
            IsSimulationAgent =
                health.Capabilities?.Contains(
                    AgentCapability.Simulation,
                    StringComparer.OrdinalIgnoreCase) == true ||
                string.Equals(
                    health.Status,
                    "SIMULATION",
                    StringComparison.OrdinalIgnoreCase);
            AgentState = UiText.Format(
                "AgentProtocolRole",
                UiText.Get(IsSimulationAgent ? "StationTuning" : "StationConnected"),
                health.ProtocolVersion,
                UiText.Get(health.AccessRole?.ToLowerInvariant() switch
                {
                    "operator" => "AgentRoleOperator",
                    "robot" => "AgentRoleRobot",
                    "viewer" or "monitor" => "AgentRoleViewer",
                    _ => "AgentRoleUnknown"
                }));
            IsAgentOnline = true;
            ApplySettings(settings);
            ApplyStatus(status);
            ApplyQsoRobotArmStatus(robotArm);
            ApplyLogbookSnapshot(logbook, logbookKeysBeforeRequest);
            await RefreshStationSessionAsync(_lifetimeToken).ConfigureAwait(true);
        }).ConfigureAwait(true);

    public async Task StartListeningAsync() => await RunUiOperationAsync(
        UiText.Get("StartingReceive"),
        async () =>
        {
            if (_readOnlyObserver) return;

            if (ReceiveControlBusy) throw new InvalidOperationException(ReceiveBlockReason);
            ConfigureReceiveRequest configuration = ParseReceiveConfiguration();
            bool wasListening = IsListening;
            AgentStatusResponse status;
            if (!HasControl)
            {
                status = await RequestReceptionAsync(configuration).ConfigureAwait(true);
                VerifyReceiveResult(status, configuration);
                _ownsActiveReceive = false;
                AddTimeline(UiText.Get(
                    wasListening
                        ? "FrequencyAndModeAppliedAudioDecoderRestarted"
                        : "ReceiveStartedWithoutControl"));
                return;
            }
            status = await WithLeaseAsync(
                    async (token, cancellationToken) =>
                    {
                        try
                        {
                            if (wasListening)
                            {
                                await _agent.StopAudioMonitorAsync(token, cancellationToken)
                                    .ConfigureAwait(true);
                            }

                            AgentStatusResponse connected = await _agent.ConnectRadioAsync(
                                    token,
                                    cancellationToken)
                                .ConfigureAwait(true);
                            EnsureRadioConnected(connected);
                            AgentStatusResponse configured = await _agent.ConfigureReceiveAsync(
                                    token,
                                    configuration,
                                    cancellationToken)
                                .ConfigureAwait(true);
                            EnsureRadioConnected(configured);
                            AgentStatusResponse monitoring = await _agent.StartAudioMonitorAsync(
                                    token,
                                    cancellationToken)
                                .ConfigureAwait(true);
                            if (!monitoring.Audio.IsMonitoring)
                            {
                                throw new InvalidOperationException(
                                    monitoring.Audio.LastError is { Length: > 0 } issue ? UiText.DescribeDeviceError(issue, "AudioInputFailed") : UiText.Get("AudioMonitorIsNotRunning"));
                            }

                            return monitoring;
                        }
                        catch
                        {
                            await TryEmergencyRestoreAsync().ConfigureAwait(true);
                            throw;
                        }
                    })
                .ConfigureAwait(true);
            VerifyReceiveResult(status, configuration);
            _ownsActiveReceive = true;
            AddTimeline(
                wasListening
                    ? UiText.Get("FrequencyAndModeAppliedAudioDecoderRestarted")
                    : UiText.Get("ReceiveStartedByTheOperator"));
        }).ConfigureAwait(true);

    public async Task StopListeningAsync() => await RunUiOperationAsync(
        UiText.Get("StoppingAndRestoringTheRadio"),
        async () =>
        {
            AgentStatusResponse status = await WithLeaseAsync(
                    async (token, cancellationToken) =>
                    {
                        await _agent.StopAudioMonitorAsync(token, cancellationToken)
                            .ConfigureAwait(true);
                        return await _agent.DisconnectRadioAsync(token, cancellationToken)
                            .ConfigureAwait(true);
                    })
                .ConfigureAwait(true);
            ApplyStatus(status);
            _ownsActiveReceive = false;
            AddTimeline(UiText.Get("ReceiveStoppedTheOriginalRadioStateWasRestored"));
        }).ConfigureAwait(true);

    public async Task EmergencyStopAsync()
    {
        Interlocked.Increment(ref _emergencyStopRequests);
        EmergencyStopButtonText = UiText.Get("StoppingUpper");
        try
        {
            await RunUiOperationAsync(
                UiText.Get("HighPrioritySTOP"),
                async () =>
                {
                    if (_readOnlyObserver) throw new InvalidOperationException(UiText.Get("ObserverReadOnlyDetail"));
                    try
                    {
                        StopResponse response = await _agent.StopAsync(_lifetimeToken).ConfigureAwait(true);
                        if (!response.Accepted)
                            throw new InvalidOperationException(UiText.Get("SafeRxNotConfirmed"));
                    }
                    catch (HttpRequestException exception)
                    {
                        ApplyStatus(await _agent.GetStatusAsync(_lifetimeToken).ConfigureAwait(true));
                        throw new InvalidOperationException(UiText.Get("SafeRxNotConfirmed"), exception);
                    }
                    _requestedRunMode = null;
                    _qsoInterrupted = _qsoAssistant?.RemoteCallsign is not null && !IsQsoCompletionVisible;
                    AddTimeline(UiText.Get("STOPAcceptedByAgent"));
                    StopTransmitVisualization(UiText.Get("TXSTOPPEDRestoring"));
                    _ownsActiveReceive = false;
                    _ownsActiveTransmission = false;
                    ApplyStatus(await _agent.GetStatusAsync(_lifetimeToken).ConfigureAwait(true));
                }).ConfigureAwait(true);
        }
        finally
        {
            if (Interlocked.Decrement(ref _emergencyStopRequests) == 0)
                EmergencyStopButtonText = "STOP";
        }
    }

    public async Task SendCwAsync()
    {
        // Кнопка и Ctrl+Enter запускают одну и ту же отправку. Повторный вызов не ставим в очередь.
        if (IsBusy || _ownsActiveTransmission || IsStationTransmitting || _radioSafetyFault) return;
        CwSendPreview preview;
        try
        {
            preview = ParseSendPreview();
        }
        catch (ArgumentException exception)
        {
            StatusMessage = UiText.DescribeFailure(exception);
            return;
        }

        await RunUiOperationAsync(
            UiText.Get("ManualCWTransmission"),
            async () =>
            {
                _ownsActiveTransmission = true;
                bool stationOwnsReception = SupportsStationSession;
                bool resumeReceive = !stationOwnsReception && _ownsActiveReceive && IsListening;
                bool sendRequested = false;
                bool confirmedReturnToReceive = false;
                try
                {
                    SendCwResponse response = await WithLeaseAsync(
                            async (token, cancellationToken) =>
                            {
                                AgentStatusResponse before = await _agent.GetStatusAsync(
                                        cancellationToken)
                                    .ConfigureAwait(true);
                                bool disconnectAfter = !stationOwnsReception &&
                                    before.Radio.ConnectionState != AgentDeviceConnectionState.Connected;
                                AgentStatusResponse connected = await _agent.ConnectRadioAsync(
                                        token,
                                        cancellationToken)
                                    .ConfigureAwait(true);
                                EnsureRadioConnected(connected);
                                try
                                {
                                    sendRequested = true;
                                    SendCwResponse sent = await SendWithWatchdogAsync(
                                            token,
                                            new SendCwRequest(
                                                preview.Text,
                                                preview.WordsPerMinute,
                                                preview.FrequencyHz,
                                                preview.RfPowerLevel,
                                                AgentProtocol.ManualCwConfirmation,
                                                preview.HumanizedTiming,
                                                preview.TimingSeed,
                                                StationOwnsQsoLogging: stationOwnsReception),
                                            preview,
                                            cancellationToken)
                                        .ConfigureAwait(true);
                                    if (sent.Accepted && sent.RadioStateRestored)
                                    {
                                        confirmedReturnToReceive = true;
                                        CompleteTransmitVisualization(
                                            UiText.Get("TXCOMPLETECATConfirmedReturnToRX"));
                                        TransmitState = UiText.Format("CharactersSentRadioRestored", sent.CharacterCount);
                                        if (sent.ReceptionReady is false) TransmitState += " " + UiText.Get("CwReplyAudioOff");
                                        AddTimeline(TransmitState);
                                    }

                                    if (confirmedReturnToReceive && !stationOwnsReception)
                                    {
                                        await CompleteQsoStepAsync(
                                                token,
                                                preview,
                                                cancellationToken)
                                            .ConfigureAwait(true);
                                    }

                                    if (resumeReceive)
                                    {
                                        AgentStatusResponse monitoring =
                                            await _agent.StartAudioMonitorAsync(
                                                    token,
                                                    cancellationToken)
                                                .ConfigureAwait(true);
                                        ApplyStatus(monitoring);
                                    }

                                    return sent;
                                }
                                finally
                                {
                                    if (disconnectAfter)
                                    {
                                        await _agent.DisconnectRadioAsync(token, CancellationToken.None)
                                            .ConfigureAwait(true);
                                    }
                                }
                            }, requestedDurationSeconds: 180).ConfigureAwait(true);
                    if (!response.Accepted || !response.RadioStateRestored)
                    {
                        throw new InvalidOperationException(
                            UiText.Get("AgentDidNotConfirmFullRadioRestorationAfterTransmission"));
                    }

                    LastConfirmedManualText = preview.Text;
                    if (stationOwnsReception)
                    {
                        _serverDraftDirty = false;
                        await RefreshStationSessionAsync(_lifetimeToken).ConfigureAwait(true);
                    }
                    else
                        AddTrafficMessage(response.CompletedAtUtc, OperatorTrafficDirection.Transmitted,
                            preview.Text, $"{response.WordsPerMinute} WPM", frequencyHz: preview.FrequencyHz);
                }
                catch (HttpRequestException exception) when (!confirmedReturnToReceive &&
                    AgentApiClient.GetErrorCode(exception) == AgentProtocol.ReceiveNotReadyErrorCode)
                {
                    TransmitState = UiText.Get("CwReceivePreparationFailed");
                    StopTransmitVisualization(TransmitState);
                    throw new InvalidOperationException(TransmitState, exception);
                }
                catch when (!sendRequested)
                {
                    TransmitState = UiText.Get("CwTextNotSent");
                    throw;
                }
                catch when (!confirmedReturnToReceive)
                {
                    StopTransmitVisualization(UiText.Get("TXINTERRUPTEDRunningSTOPRestore"));
                    TransmitState = UiText.Get("ErrorOrTimeoutSTOPRestoreRequested");
                    _ownsActiveReceive = false;
                    IsListening = false;
                    await TryEmergencyRestoreAsync().ConfigureAwait(true);
                    throw;
                }
                finally
                {
                    _ownsActiveTransmission = false;
                }
            }).ConfigureAwait(true);
    }

    public async Task GiveCqAsync()
    {
        if (SelectedRunMode != AgentRunMode.SemiAutomatic)
        {
            StatusMessage = UiText.Get("TheCallCQButtonIsAvailableInSemiAutomaticMode");
            return;
        }

        if (SupportsStationSession) { await GiveServerCqAsync().ConfigureAwait(true); return; }

        if (_qsoAssistant is null)
        {
            InitializeQsoAssistant();
        }

        if (_qsoAssistant is null)
        {
            StatusMessage = UiText.Get("ConfigureTheOperatorProfileFirst");
            return;
        }

        try
        {
            if (_qsoAssistant.Phase == QsoPhase.Completed && _qsoLogged)
                InitializeQsoAssistant();
            QsoSuggestion suggestion = _qsoAssistant!.PrepareOutgoingCq();
            _pendingQsoSuggestion = suggestion;
            TransmitText = suggestion.Text;
            QsoRemoteCallsign = "—";
            QsoPhaseText = FormatQsoPhase(_qsoAssistant.Phase);
            QsoExplanation = DescribeQsoSuggestion(suggestion);
            AddTimeline(
                UiText.Get("GeneralCQCallPrepared"));
            StatusMessage = UiText.Get("CQPrepared");
        }
        catch (InvalidOperationException exception)
        {
            StatusMessage = UiText.DescribeFailure(exception);
            return;
        }
    }

    public async Task StartCqRobotAsync()
    {
        if (_readOnlyObserver) { StatusMessage = UiText.Get("ObserverReadOnlyDetail"); return; }
        _qsoAssistant?.UpdatePendingText(TransmitText);
        CqRobotArmPreview preview;
        try
        {
            preview = ParseCqRobotPreview();
        }
        catch (ArgumentException exception)
        {
            StatusMessage = UiText.DescribeFailure(exception);
            return;
        }

        QsoRobotArmStatus capability = await _agent
            .GetQsoRobotArmStatusAsync(_lifetimeToken)
            .ConfigureAwait(true);
        ApplyQsoRobotArmStatus(capability);
        if (!capability.CapabilityEnabled)
        {
            StatusMessage =
                UiText.Get("QSORobotCapabilityIsUnavailableRestartCWCopilotAgentExe");
            return;
        }

        if (!_confirmCqRobotArm(preview))
        {
            StatusMessage = UiText.Get("CqRobotArmingCancelled");
            return;
        }

        if (SupportsStationSession) { await StartServerCqAsync(preview).ConfigureAwait(true); return; }

        await RunUiOperationAsync(
            UiText.Get("CQRobotSession"),
            async () =>
            {
                _cqRobotActive = true;
                _qsoInterrupted = false;
                OnPropertyChanged(nameof(CanChangeRunMode));
                _activeRobotSessionControl = new RobotSessionControl();
                ((AsyncRelayCommand)StopAfterCurrentQsoCommand).RaiseCanExecuteChanged();
                _ownsActiveTransmission = true;
                _cqRobotStage = UiText.Get("StartingCWReceiveAndCheckingInterlocks");
                _cqRobotStageCode = "starting";
                _cqCallsSent = 0;
                _cqMaximumCalls = preview.MaximumCqCalls;
                _cqCycleNumber = 1;
                _cqRobotDeadlineUtc = null;
                _cqRobotStageStartedUtc = DateTimeOffset.UtcNow;
                _cqRobotInitiateCq = preview.InitiateCq;
                _cqRobotReplyWaitSeconds = preview.ReplyWaitSeconds;
                _cqRobotCycleListenSeconds = preview.CycleListenSeconds;
                CqRobotActivity = UiText.Get("PREPARING");
                CqRobotCurrentAction = UiText.Get("AgentConnectsCATConfiguresCWRXAndOpensUSBAudio");
                CqRobotTransmitText = "—";
                CqRobotNextAction = preview.InitiateCq
                    ? UiText.Get("AfterChecksObserveTheQuietWindowBeforeTheFirstCQ")
                    : UiText.Get("AfterChecksContinuouslyListenForAnotherStationSCQ");
                CqRobotPlan = preview.InitiateCq
                    ? UiText.Format(
                        "QsoRobotCqPlan",
                        preview.QuietSeconds,
                        preview.MaximumCqCalls,
                        preview.ReplyWaitSeconds,
                        preview.CycleListenSeconds)
                    : UiText.Get("QsoRobotReplyOnlyPlan");
                UpdateCqRobotDisplay();
                Task countdown = RunCqRobotCountdownAsync();
                QsoRobotAuditJournal? journal = null;
                try
                {
                    journal = await QsoRobotAuditJournal.CreateAsync(
                            DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory)
                                .UserDiagnosticsDirectory,
                            DateTimeOffset.UtcNow,
                            _lifetimeToken)
                        .ConfigureAwait(true);
                    DesktopQsoRobotSink sink = new(this, journal);
                    QsoRobotAgentRunner runner = new(
                        _agent,
                        TimeProvider.System,
                        sink,
                        sink,
                        _activeRobotSessionControl,
                        _qsoAssistant?.Phase == QsoPhase.Completed ? null : _qsoAssistant);
                    _activeQsoRunner = runner;
                    QsoRobotAgentRunResult result = await runner.RunAsync(
                            new QsoRobotAgentRunOptions(
                                preview.FrequencyHz,
                                preview.RfPowerLevel,
                                preview.WordsPerMinute,
                                preview.SessionDurationSeconds,
                                InitiateCq: preview.InitiateCq && _qsoAssistant?.RemoteCallsign is null,
                                preview.MaximumCqCalls,
                                preview.QuietSeconds,
                                preview.ReplyWaitSeconds,
                                preview.CycleListenSeconds,
                                ContinueAfterCompletedQso: true,
                                ExistingLeaseToken: _controlLeaseToken ??
                                    throw new InvalidOperationException(
                                        UiText.Get("TakeControlOfAgentFirst")),
                                HumanizedTiming: preview.HumanizedTiming,
                                TimingSeed: preview.TimingSeed,
                                WorkedBeforeWindowHours:
                                    _operatingPreferences.WorkedBeforeWindowHours,
                                ExchangeTimeoutSeconds:
                                    _operatingPreferences.RobotExchangeTimeoutSeconds,
                                ClosingTimeoutSeconds:
                                    _operatingPreferences.RobotClosingTimeoutSeconds,
                                MaximumPhaseRetries:
                                    _operatingPreferences.RobotMaximumPhaseRetries,
                                CooldownSeconds:
                                    _operatingPreferences.RobotCooldownSeconds,
                                QsoStartedAtUtc: _qsoStartedAtUtc),
                            _lifetimeToken)
                        .ConfigureAwait(true);
                    _qsoAssistant = runner.Session;
                    _pendingQsoSuggestion = _qsoAssistant?.PendingSuggestion;
                    _qsoInterrupted = !result.Completed && result.Outcome != "mode_handoff" &&
                        _qsoAssistant?.RemoteCallsign is not null;
                    await journal.AppendResultAsync(result, CancellationToken.None)
                        .ConfigureAwait(true);
                    bool passiveReceive = result.Outcome is
                        "session_timeout" or "transmission_limit_reached" or "attempt_limit";
                    _cqRobotStage = result.Completed
                        ? UiText.Get("QSOCompletedAndLoggedToADIF")
                        : passiveReceive
                            ? UiText.Get("AutomaticTXFinishedPassiveReceiveContinues")
                            : UiText.Format("SessionStopped", DescribeRobotOutcome(result.Outcome, result.Completed));
                    _cqRobotStageCode = "finished";
                    CqRobotActivity = passiveReceive
                        ? UiText.Get("RXPASSIVERECEIVE")
                        : UiText.Get("Finished");
                    CqRobotTransmitText = "—";
                    CqRobotNextAction = passiveReceive
                        ? UiText.Get("AutoTXDisarmedDecodingAndTheOperatorLogContinueRepliesAreNot")
                        : UiText.Get("SessionCompletedRadioRestored");
                    QsoPhaseText = result.Completed
                        ? UiText.Get("QSOCompleted")
                        : passiveReceive
                            ? UiText.Get("PassiveReceive")
                            : UiText.Get("CQRobotStopped");
                    QsoExplanation = result.Outcome == "mode_handoff"
                        ? UiText.Get("QsoModeSwitchComplete") : passiveReceive
                        ? UiText.Format("RobotPassiveResult", DescribeRobotOutcome(result.Outcome, result.Completed))
                        : UiText.Format("RobotRestoredResult", DescribeRobotOutcome(result.Outcome, result.Completed));
                    AddTimeline(
                        passiveReceive
                            ? UiText.Format(
                                "CqRobotDisarmedAudit",
                                DescribeRobotOutcome(result.Outcome, result.Completed),
                                result.Audit.Count)
                            : UiText.Format(
                                "CqRobotFinished",
                                DescribeRobotOutcome(result.Outcome, result.Completed),
                                result.Audit.Count));
                }
                finally
                {
                    if (journal is not null)
                    {
                        await journal.DisposeAsync().ConfigureAwait(true);
                    }

                    _cqRobotActive = false;
                    _activeQsoRunner = null;
                    OnPropertyChanged(nameof(CanChangeRunMode));
                    _activeRobotSessionControl?.Dispose();
                    _activeRobotSessionControl = null;
                    ((AsyncRelayCommand)StopAfterCurrentQsoCommand).RaiseCanExecuteChanged();
                    _ownsActiveTransmission = false;
                    _cqRobotDeadlineUtc = null;
                    if (_cqRobotStageCode != "finished")
                    {
                        _cqRobotStageCode = "finished";
                        CqRobotActivity = UiText.Get("STOPPED");
                        CqRobotTransmitText = "—";
                        CqRobotNextAction = UiText.Get("TheSessionIsNotActiveCheckStatusAndTimeline");
                    }

                    UpdateCqRobotDisplay();
                    await countdown.ConfigureAwait(true);
                }
            }).ConfigureAwait(true);
    }

    public async Task StartAiRobotAsync()
    {
        if (_readOnlyObserver) { StatusMessage = UiText.Get("ObserverReadOnlyDetail"); return; }
        if (SupportsStationSession) { await StartServerAiAsync().ConfigureAwait(true); return; }
        AiProviderDescriptor descriptor;
        AiRobotArmPreview preview;
        AiConversationProviderHandle? providerHandle = null;
        try
        {
            _aiSettings = await _aiSettingsStore.LoadAsync(_lifetimeToken)
                .ConfigureAwait(true);
            descriptor = AiProviderCatalog.GetRequired(_aiSettings.ProviderId);
            preview = ParseAiRobotPreview(descriptor.DisplayName);
            string? readinessIssue = ValidateAiRobotConfiguration(descriptor);
            if (readinessIssue is not null)
            {
                SetAiRobotReadinessIssue(readinessIssue);
                QsoPhaseText = UiText.Get("AiRobotConfigurationRequired");
                QsoExplanation = readinessIssue;
                StatusMessage = UiText.Format("AiRobotNotReady", readinessIssue);
                return;
            }

            SetAiRobotReadinessIssue(null);

            string expectedCredentialId = WindowsCredentialManagerAiStore.BuildCredentialId(
                _aiSettings.ProviderId);
            if (_aiSettings.CredentialId is not null &&
                !_aiSettings.CredentialId.Equals(expectedCredentialId, StringComparison.Ordinal))
            {
                throw new AiProviderException(
                    "credential_reference_invalid",
                    UiText.Get("TheAICredentialReferenceDoesNotMatchTheSelectedProvider"));
            }

            string? credential = _aiSettings.CredentialId is null
                ? null
                : _aiCredentialStore.Read(expectedCredentialId);
            providerHandle = _aiProviderFactory.Create(
                new AiProviderClientOptions(
                    _aiSettings.ProviderId,
                    _aiSettings.Model,
                    _aiSettings.Endpoint,
                    credential,
                    _aiSettings.GigaChatScope));
        }
        catch (Exception exception) when (exception is InvalidDataException or
            InvalidOperationException or ArgumentException or IOException)
        {
            providerHandle?.Dispose();
            SetAiRobotReadinessIssue(UiText.DescribeFailure(exception));
            QsoPhaseText = UiText.Get("AiRobotConfigurationRequired");
            QsoExplanation = UiText.DescribeFailure(exception);
            StatusMessage = UiText.Format("AiRobotNotReady", UiText.DescribeFailure(exception));
            return;
        }

        QsoRobotArmStatus capability = await _agent
            .GetQsoRobotArmStatusAsync(_lifetimeToken)
            .ConfigureAwait(true);
        ApplyQsoRobotArmStatus(capability);
        if (!capability.CapabilityEnabled)
        {
            providerHandle.Dispose();
            string message = UiText.Get("AutomaticTXIsDisabledOnAgent");
            SetAiRobotReadinessIssue(message);
            QsoPhaseText = UiText.Get("AiRobotConfigurationRequired");
            QsoExplanation = message;
            StatusMessage = message;
            return;
        }

        if (!_robotCredentialAllowed)
        {
            providerHandle.Dispose();
            string message = UiText.Get("AiRobotControlRoleRequired");
            SetAiRobotReadinessIssue(message);
            QsoPhaseText = UiText.Get("AiRobotConfigurationRequired");
            QsoExplanation = message;
            StatusMessage = message;
            return;
        }

        if (!_confirmAiRobotArm(preview))
        {
            providerHandle.Dispose();
            StatusMessage = UiText.Get("AiRobotArmingCancelled");
            return;
        }

        await RunUiOperationAsync(
            UiText.Get("AIRobotSession"),
            async () =>
            {
                ResetAiPreviewSession();
                _aiRobotActive = true;
                _qsoInterrupted = false;
                OnPropertyChanged(nameof(CanChangeRunMode));
                _activeRobotSessionControl = new RobotSessionControl();
                ((AsyncRelayCommand)StopAfterCurrentQsoCommand).RaiseCanExecuteChanged();
                _ownsActiveTransmission = true;
                _cqRobotStageCode = "starting";
                OnPropertyChanged(nameof(IsAiRobotSessionReady));
                _cqCallsSent = 0;
                _cqMaximumCalls = preview.MaximumCqCalls;
                _cqCycleNumber = 1;
                _cqRobotDeadlineUtc = null;
                _cqRobotStageStartedUtc = DateTimeOffset.UtcNow;
                _cqRobotInitiateCq = preview.InitiateCq;
                _cqRobotReplyWaitSeconds = preview.ReplyWaitSeconds;
                _cqRobotCycleListenSeconds = preview.ListenBetweenCqCyclesSeconds;
                CqRobotActivity = UiText.Get("PREPARINGAI");
                CqRobotCurrentAction =
                    UiText.Get("AgentConnectsCATConfiguresCWRXAndOpensUSBAudio");
                CqRobotTransmitText = "—";
                CqRobotNextAction = preview.RemoteCallsign is null
                    ? preview.InitiateCq
                        ? UiText.Get("ListenIfTheFrequencyRemainsQuietProceedWithYourOwnCQ")
                        : UiText.Get("ListenForTheFirstRecognizedCQOrACallAddressedToYou")
                    : UiText.Format("ListenOnlyFor", preview.RemoteCallsign);
                CqRobotPlan = UiText.Format(
                    "AiRobotPlan",
                    preview.InitiateCq
                        ? UiText.Format(
                            "AiRobotOwnCqPlanLine",
                            preview.MaximumCqCalls)
                        : UiText.Get("AiRobotNoOwnCqPlanLine"),
                    preview.ProviderDisplayName,
                    preview.MaximumMessages);
                QsoPhaseText = UiText.Get("AiRobotStarting");
                _aiRemoteCallsign = preview.RemoteCallsign;
                QsoRemoteCallsign =
                    preview.RemoteCallsign ?? UiText.Get("AutomaticSelection");
                QsoExplanation =
                    UiText.Get("AIReceivesOnlyOperatorApprovedDataTheKeyRemainsInWindowsCredential");
                Task countdown = RunCqRobotCountdownAsync();

                await using AiRobotAuditJournal journal = await AiRobotAuditJournal.CreateAsync(
                        DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory)
                            .UserDiagnosticsDirectory,
                        DateTimeOffset.UtcNow,
                        _lifetimeToken)
                    .ConfigureAwait(true);
                DesktopAiRobotSink sink = new(this, journal);
                try
                {
                    AiRobotAgentRunner runner = new(
                        _agent,
                        providerHandle.Provider,
                        new AiOperatorDisclosure(
                            _aiSettings.ShareName,
                            _aiSettings.ShareQth,
                            _aiSettings.ShareLocator,
                            _aiSettings.ShareCountry,
                            _aiSettings.ShareCity),
                        TimeProvider.System,
                        sink,
                        sink,
                        _activeRobotSessionControl);
                    AiRobotAgentRunResult result = await runner.RunAsync(
                            new AiRobotAgentRunOptions(
                                preview.FrequencyHz,
                                _qsoAssistant?.RemoteCallsign ?? preview.RemoteCallsign,
                                preview.RfPowerLevel,
                                preview.WordsPerMinute,
                                preview.SessionDurationSeconds,
                                preview.MaximumMessages,
                                _aiSettings.MaximumHistoryTurns,
                                ExistingLeaseToken: _controlLeaseToken ??
                                    throw new InvalidOperationException(
                                        UiText.Get("TakeControlOfAgentFirst")),
                                HumanizedTiming: preview.HumanizedTiming,
                                TimingSeed: preview.TimingSeed,
                                InitiateCq: preview.InitiateCq && _qsoAssistant?.RemoteCallsign is null,
                                MaximumCqCalls: preview.MaximumCqCalls,
                                ListenBeforeTransmitSeconds: preview.ListenBeforeTransmitSeconds,
                                ReplyWaitSeconds: preview.ReplyWaitSeconds,
                                ListenBetweenCqCyclesSeconds:
                                    preview.ListenBetweenCqCyclesSeconds,
                                WorkedBeforeWindowHours:
                                    _operatingPreferences.WorkedBeforeWindowHours,
                                CooldownSeconds:
                                    _operatingPreferences.RobotCooldownSeconds,
                                InitialHistory: BuildAiHandoffHistory(),
                                PendingReceivedText: TrafficMessages.FirstOrDefault()?.IsReceived == true
                                    ? TrafficMessages[0].Text : null),
                            _lifetimeToken)
                        .ConfigureAwait(true);
                    await journal.AppendResultAsync(result, CancellationToken.None)
                        .ConfigureAwait(true);
                    CqRobotActivity = UiText.Get("AICOMPLETED");
                    _qsoInterrupted = !result.Completed && result.Outcome != "mode_handoff" &&
                        _qsoAssistant?.RemoteCallsign is not null;
                    CqRobotTransmitText = "—";
                    CqRobotNextAction = UiText.Get("AutoTXIsOffRadioRestored");
                    QsoPhaseText = UiText.Get("AiRobotCompleted");
                    QsoExplanation = result.Outcome == "mode_handoff"
                        ? UiText.Get("QsoModeSwitchComplete")
                        : UiText.Format("AiRobotResult", DescribeRobotOutcome(result.Outcome, result.Completed), result.MessagesSent);
                    AddTimeline(UiText.Format(
                        "AiRobotFinished",
                        DescribeRobotOutcome(result.Outcome, result.Completed),
                        result.MessagesSent));
                }
                finally
                {
                    _aiRobotActive = false;
                    OnPropertyChanged(nameof(CanChangeRunMode));
                    _activeRobotSessionControl?.Dispose();
                    _activeRobotSessionControl = null;
                    ((AsyncRelayCommand)StopAfterCurrentQsoCommand).RaiseCanExecuteChanged();
                    _ownsActiveTransmission = false;
                    _cqRobotDeadlineUtc = null;
                    OnPropertyChanged(nameof(IsAiRobotSessionReady));
                    providerHandle.Dispose();
                    await countdown.ConfigureAwait(true);
                }
            }).ConfigureAwait(true);
    }

    public Task StopAfterCurrentQsoAsync()
    {
        if (SupportsStationSession) return PauseServerSessionAfterQsoAsync();
        if (_activeRobotSessionControl?.RequestStopAfterCurrentQso() == true)
        {
            StatusMessage = UiText.Get("StopAfterCurrentQsoRequested");
            AddTimeline(UiText.Get("StopAfterCurrentQsoRequested"));
            CqRobotNextAction = UiText.Get("RobotWillStopAfterCurrentQso");
        }

        ((AsyncRelayCommand)StopAfterCurrentQsoCommand).RaiseCanExecuteChanged();
        return Task.CompletedTask;
    }

    public Task ResetQsoAsync()
    {
        if (SupportsStationSession) return ResetServerQsoAsync();
        if (_qsoAssistant is not null)
        {
            _qsoAssistant.Reset();
        }

        _pendingQsoSuggestion = null;
        _qsoLogged = false;
        _qsoStartedAtUtc = null;
        _qsoReceiveBuffer = string.Empty;
        HideQsoCompletion();
        if (SelectedRunMode == AgentRunMode.SemiAutomatic)
        {
            QsoPhaseText = UiText.Get("AwaitingCq");
            QsoRemoteCallsign = "—";
            QsoExplanation = UiText.Get("ManualListeningHint");
        }
        else if (SelectedRunMode == AgentRunMode.AiRobot)
        {
            ResetAiPreviewSession();
            QsoPhaseText = UiText.Get("AiPreviewWaiting");
            QsoRemoteCallsign = "—";
            QsoExplanation =
                UiText.Get("AIHistoryClearedTheReplyRemainsEditableAutomaticTXIsOff");
        }
        else if (SelectedRunMode == AgentRunMode.QsoRobot)
        {
            QsoPhaseText = UiText.Get("QsoRobotReady");
            QsoRemoteCallsign = "—";
            QsoExplanation = UiText.Get("CheckThatTheCWFrequencyIsClearAndReviewTheSessionParameters");
        }
        else
        {
            ClearQsoState(UiText.Get("ManualMode"), UiText.Get("SemiAutomaticHintsDisabled"));
        }

        return Task.CompletedTask;
    }

    public async Task PrepareForCloseAsync(bool keepReceiving = false)
    {
        if (_disposed)
        {
            return;
        }

        await FlushServerDraftOnCloseAsync().ConfigureAwait(true);

        _operatingPreferencesSaveDelay?.Cancel();
        if (_operatingPreferencesLoaded && _operatingPreferencesStore is not null)
        {
            try
            {
                await _operatingPreferencesStore.SaveAsync(
                        CaptureOperatingPreferences(),
                        CancellationToken.None)
                    .ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is IOException or
                UnauthorizedAccessException)
            {
                _diagnosticLog?.Invoke(
                    $"Operating preferences were not saved while closing: {exception.Message}");
            }
        }

        try
        {
            if ((_ownsActiveReceive && !keepReceiving) || _ownsActiveTransmission)
            {
                // Shutdown STOP must remain usable after BeginClose has cancelled
                // startup, polling and other non-essential Desktop operations.
                using CancellationTokenSource timeout = new();
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                await _agent.StopAsync(timeout.Token).ConfigureAwait(true);
                _ownsActiveReceive = false;
                _ownsActiveTransmission = false;
                IsListening = false;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or
            InvalidDataException or OperationCanceledException)
        {
            StatusMessage = UiText.Format(
                "RestoreClosingFailed",
                UiText.DescribeFailure(exception));
        }
        finally
        {
            try
            {
                await ReleaseControlLeaseCoreAsync(CancellationToken.None).ConfigureAwait(true);
            }
            catch (HttpRequestException)
            {
                // The lease is time-limited and expires on Agent without Desktop participation.
            }
        }
    }

    public void BeginClose()
    {
        lock (_lifecycleSync)
        {
            if (_closeRequested)
            {
                return;
            }

            _closeRequested = true;
        }

        _lifetime.Cancel();
    }

    private async Task<T> WithLeaseAsync<T>(
        Func<string, CancellationToken, Task<T>> operation,
        int requestedDurationSeconds = 60)
    {
        if (_readOnlyObserver) throw new InvalidOperationException(UiText.Get("ObserverReadOnlyDetail"));
        if (_controlLeaseToken is string ownedToken)
        {
            return await operation(ownedToken, _lifetimeToken).ConfigureAwait(true);
        }

        // This fallback supports headless and unit-test ViewModel calls. The regular GUI
        // blocks hardware commands until the operator explicitly takes control.
        OperatorLeaseResponse lease = await _agent.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest(
                    "CWCopilot Desktop",
                    requestedDurationSeconds),
                _lifetimeToken)
            .ConfigureAwait(true);
        try
        {
            return await operation(lease.LeaseToken, _lifetimeToken).ConfigureAwait(true);
        }
        finally
        {
            await _agent.ReleaseLeaseAsync(lease.LeaseToken, CancellationToken.None)
                .ConfigureAwait(true);
        }
    }

    private async Task RunUiOperationAsync(string description, Func<Task> operation)
    {
        if (_disposed)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = description;
        try
        {
            await operation().ConfigureAwait(true);
            // Сохраняем точный результат операции, в том числе ожидание ответа на запрос управления.
            if (StatusMessage == description)
                StatusMessage = UiText.Format("OperationCompleted", description);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            StatusMessage = UiText.Get("OperationCancelledWhileClosingTheApplication");
        }
        catch (OperationCanceledException)
        {
            IsAgentOnline = false;
            AgentState = UiText.Get("Unavailable");
            StatusMessage = UiText.Get("ClientOfflineHelp");
        }
        catch (HttpRequestException exception) when (exception.StatusCode is null)
        {
            IsAgentOnline = false;
            AgentState = UiText.Get("Unavailable");
            StatusMessage = UiText.Get("ClientCannotConnectHelp");
            AddTimeline(StatusMessage);
        }
        catch (HttpRequestException exception) when (
            exception.StatusCode == System.Net.HttpStatusCode.Conflict &&
            description == UiText.Get("AcquiringControl") &&
            _observedLease is not null)
        {
            StatusMessage = ReceiveBlockReason;
            AddTimeline(UiText.Get("ControlRequestRejectedAnActiveLeaseCannotBeTakenOver"));
        }
        catch (HttpRequestException exception)
        {
            StatusMessage = UiText.DescribeFailure(exception);
            AddTimeline(UiText.Format("OperationFailedReason", StatusMessage));
        }
        catch (InvalidDataException exception)
        {
            IsAgentOnline = false;
            AgentState = UiText.Get("InvalidResponse");
            StatusMessage = UiText.DescribeFailure(exception);
            AddTimeline(UiText.Format("ProtocolIssue", StatusMessage));
        }
        catch (Exception exception) when (exception is InvalidOperationException or
            ArgumentException or TimeoutException)
        {
            StatusMessage = UiText.DescribeFailure(exception,
                description == UiText.Get("StartingReceive") ? "AudioReconnectFailed" : "ErrorDesktop");
            AddTimeline(UiText.Format("OperationFailedReason", StatusMessage));
        }
        finally
        {
            IsBusy = false;
            if (_requestedRunMode is { } requested)
            {
                _requestedRunMode = null;
                SelectedRunMode = requested;
            }
        }
    }

    private async Task WatchEventsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                AgentHealthResponse health = await _agent.GetHealthAsync(cancellationToken).ConfigureAwait(false);
                _uiContext.Post(static state =>
                {
                    (MainWindowViewModel model, AgentHealthResponse value) =
                        ((MainWindowViewModel, AgentHealthResponse))state!;
                    if (model._disposed || model._closeRequested) return;
                    long generation = model._stationServerGeneration;
                    model.DetectStationSession(value);
                    if (!model.IsAgentOnline || generation != model._stationServerGeneration)
                        _ = model.RefreshStatusFromEventAsync();
                }, (this, health));
                await foreach (AgentEvent agentEvent in _agent.WatchEventsAsync(cancellationToken)
                    .ConfigureAwait(false))
                {
                    _uiContext.Post(static state =>
                    {
                        (MainWindowViewModel viewModel, AgentEvent value) =
                            ((MainWindowViewModel, AgentEvent))state!;
                        viewModel.ApplyEvent(value);
                    }, (this, agentEvent));
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (
                exception is HttpRequestException or OperationCanceledException or
                    JsonException or InvalidDataException)
            {
                _uiContext.Post(static state =>
                {
                    (MainWindowViewModel viewModel, string message) =
                        ((MainWindowViewModel, string))state!;
                    viewModel.IsAgentOnline = false;
                    viewModel.AgentState = UiText.Get("Reconnecting");
                    viewModel.StatusMessage = message;
                    viewModel.AgentConnectionLost?.Invoke(message);
                }, (this, exception is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized }
                    ? UiText.Get("ClientAccessHelp") : UiText.Get("ClientOfflineHelp")));
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task TryEmergencyRestoreAsync()
    {
        try
        {
            await _agent.StopAsync(CancellationToken.None).ConfigureAwait(true);
            AddTimeline(UiText.Get("AutomaticSTOPRestoreCompletedAfterTheStartupError"));
        }
        catch (Exception exception) when (exception is HttpRequestException or
            InvalidDataException or InvalidOperationException)
        {
            AddTimeline(UiText.Format("RestoreError", UiText.DescribeFailure(exception)));
        }
    }

    private void ApplyEvent(AgentEvent agentEvent)
    {
        AgentEventReceived?.Invoke(agentEvent);
        if (agentEvent.CwReception is not null)
        {
            ApplyReceptionPreview(agentEvent.CwReception);
            return;
        }
        if (agentEvent.AudioVisualization is not null)
        {
            ApplyAudioVisualization(agentEvent.AudioVisualization);
            return;
        }

        if (HasControl && !_handoffReviewInFlight &&
            agentEvent.Type is AgentEventType.OperatorHandoffRequested or
                AgentEventType.StatusChanged)
        {
            _handoffReviewInFlight = true;
            _ = ReviewOperatorHandoffAsync();
        }

        if (agentEvent.Type == AgentEventType.CwTransmitStarted)
        {
            StartTransmitVisualizationFromHardware();
        }

        if (agentEvent.UncertainCw is { } uncertainReception)
        {
            ApplyUncertainReception(uncertainReception);
        }
        else if (agentEvent.DecodedCw is not null && (agentEvent.Type == AgentEventType.Warning ||
            agentEvent.Type == AgentEventType.CwDecoded && agentEvent.DecodedCw.Confidence < 0.65))
        {
            ApplyUncertainReception(agentEvent.DecodedCw);
        }

        if (agentEvent.DecodedCw is { Confidence: >= 0.65 } && agentEvent.Type == AgentEventType.CwDecoded)
        {
            long? receivedFrequency =
                agentEvent.DecodedCw.RadioFrequencyHz ?? _confirmedRadioFrequencyHz;
            WorkedBeforeMatch? workedBefore = TryEvaluateWorkedBefore(
                agentEvent.DecodedCw.Text,
                receivedFrequency);
            string line = $"{agentEvent.TimestampUtc.ToLocalTime():HH:mm:ss}  " +
                $"{agentEvent.DecodedCw.Text}  ·  " +
                $"{agentEvent.DecodedCw.ToneFrequencyHz:F0} Hz  ·  " +
                $"{agentEvent.DecodedCw.WordsPerMinute:F1} WPM";
            DecodedMessages.Add(line);
            Trim(DecodedMessages);
            OperatorTrafficItem trafficItem = AddTrafficMessage(
                agentEvent.TimestampUtc,
                OperatorTrafficDirection.Received,
                agentEvent.DecodedCw.Text,
                $"{agentEvent.DecodedCw.ToneFrequencyHz:F0} Hz · " +
                    $"{agentEvent.DecodedCw.WordsPerMinute:F1} WPM",
                agentEvent.DecodedCw.WordsPerMinute,
                receivedFrequency,
                workedBefore?.IsWorkedBefore == true,
                workedBefore?.IsWorkedBefore == true
                    ? UiText.Format(
                        "WorkedBeforeReason",
                        workedBefore.Callsign,
                        workedBefore.BandName)
                    : null);
            if (TryExtractRemoteCallsign(
                    agentEvent.DecodedCw.Text,
                    out string? remoteCallsign) &&
                receivedFrequency is long authoritativeFrequency)
            {
                _ = RefreshWorkedBeforeBadgeAsync(
                    trafficItem,
                    remoteCallsign!,
                    authoritativeFrequency);
            }
            ProcessQsoText(
                agentEvent.DecodedCw.Text,
                agentEvent.TimestampUtc,
                workedBefore);
        }

        if (agentEvent.Type == AgentEventType.QsoLogged &&
            agentEvent.LoggedQso is AgentLogbookEntry loggedQso)
        {
            RegisterLoggedQso(loggedQso);
        }

        if (ShouldShowInOperatorTimeline(agentEvent))
        {
            AddTimeline(
                $"{agentEvent.TimestampUtc.ToLocalTime():HH:mm:ss}  " +
                UiText.DescribeAgentEvent(agentEvent));
        }
        else
        {
            _diagnosticLog?.Invoke(
                $"Agent event {agentEvent.Type}: {agentEvent.Message.ReplaceLineEndings(" ")}");
        }
        if (agentEvent.Type is AgentEventType.StatusChanged or
            AgentEventType.OperatorLeaseAcquired or
            AgentEventType.OperatorLeaseRenewed or
            AgentEventType.OperatorLeaseReleased or
            AgentEventType.OperatorHandoffResolved or
            AgentEventType.QsoRobotArmed or
            AgentEventType.QsoRobotDisarmed ||
            agentEvent.Code is AgentEventCodes.RadioFaulted or AgentEventCodes.RadioDisconnected or AgentEventCodes.RadioNotConfigured)
        {
            _ = RefreshStatusFromEventAsync();
        }
    }

    private static bool ShouldShowInOperatorTimeline(AgentEvent agentEvent) =>
        agentEvent.Type != AgentEventType.OperatorLeaseRenewed &&
        !(agentEvent.Type == AgentEventType.StatusChanged &&
          (string.Equals(
              agentEvent.Message,
              "USB audio input level updated.",
              StringComparison.Ordinal) || string.Equals(
              agentEvent.Message,
              UiText.Get("USBAudioInputLevelUpdated"),
              StringComparison.Ordinal)));

    private void ApplyQsoRobotArmStatus(QsoRobotArmStatus status)
    {
        _qsoRobotCapabilityEnabled = status.CapabilityEnabled;
        if (_cqRobotActive)
        {
            UpdateCqRobotDisplay();
            RaiseCommandStates();
            return;
        }

        QsoRobotState = !status.CapabilityEnabled
            ? UiText.Get("QSORobotTXIsDisabledOnAgent")
            : status.IsArmed
                ? UiText.Format("RobotTxArmed", status.ExpiresAtUtc?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), status.RemainingMessages)
                : UiText.Get("QSORobotCapabilityIsAvailableButTXIsNotArmed");
        RaiseCommandStates();
    }

    private async Task RefreshStatusFromEventAsync()
    {
        long generation = _stationServerGeneration;
        try
        {
            AgentStatusResponse status = await _agent.GetStatusAsync(_lifetimeToken)
                .ConfigureAwait(true);
            QsoRobotArmStatus robotArm = await _agent
                .GetQsoRobotArmStatusAsync(_lifetimeToken)
                .ConfigureAwait(true);
            if (generation != _stationServerGeneration || _disposed || _closeRequested || status.Revision < _lastStatusRevision) return;
            ApplyStatus(status);
            ApplyQsoRobotArmStatus(robotArm);
        }
        catch (Exception exception) when (exception is HttpRequestException or
            InvalidDataException or OperationCanceledException)
        {
            if (!_lifetime.IsCancellationRequested)
            {
                StatusMessage = exception is HttpRequestException { StatusCode: null }
                    ? UiText.Get("ClientOfflineHelp") : UiText.DescribeFailure(exception);
            }
        }
    }

    private void ApplyStatus(AgentStatusResponse status)
    {
        if (status.Revision < _lastStatusRevision) return;
        _lastStatusRevision = status.Revision;
        _statusCheckTicks = Environment.TickCount64;
        _radioSafetyFault = status.Radio.ConnectionState == AgentDeviceConnectionState.Faulted;
        ApplyControlStatus(status.OperatorLease);
        ApplyStationTuning(status.Radio);
        ApplyMeterStatus(status);
        AudioState = status.Audio.IsMonitoring
            ? UiText.Format(
                "ReceiveActiveInput",
                status.Audio.InputDisplayName ?? "USB audio")
            : $"{DescribeDeviceConnectionState(status.Audio.ConnectionState)} · {(status.Audio.LastError is { Length: > 0 } issue ? UiText.DescribeDeviceError(issue, "AudioInputFailed") : UiText.Get("MonitoringIsOff"))}";
        AudioLevel = status.Audio.IsMonitoring && status.Audio.SignalRmsDbfs is double rms &&
            status.Audio.SignalPeakDbfs is double peak
            ? UiText.Format("AudioDbLevels", rms, peak)
            : UiText.Get("Level");
        if (!status.Audio.IsMonitoring)
        {
            AudioVisualizationFrame = null;
            AudioRmsPercent = 0;
            AudioPeakPercent = 0;
            _smoothedAudioRmsDbfs = null;
            _heldAudioPeakDbfs = null;
        }
        IsListening = status.Audio.IsMonitoring;
        IsAgentOnline = true;
        ApplyPresentationStatus(status);
        RaiseCommandStates();
    }

    private static string DescribeDeviceConnectionState(AgentDeviceConnectionState state) =>
        UiText.Get(state switch
        {
            AgentDeviceConnectionState.NotConfigured => "DeviceNotConfigured",
            AgentDeviceConnectionState.Disconnected => "DeviceDisconnected",
            AgentDeviceConnectionState.Connecting => "DeviceConnecting",
            AgentDeviceConnectionState.Connected => "DeviceConnected",
            _ => "DeviceFaulted"
        });

    private void ApplyAudioVisualization(AgentAudioVisualizationFrame frame)
    {
        _smoothedAudioRmsDbfs = _smoothedAudioRmsDbfs is double previousRms
            ? (previousRms * 0.65) + (frame.RmsDbfs * 0.35)
            : frame.RmsDbfs;
        _heldAudioPeakDbfs = _heldAudioPeakDbfs is double previousPeak
            ? Math.Max(frame.PeakDbfs, previousPeak - 1.2)
            : frame.PeakDbfs;
        double rms = _smoothedAudioRmsDbfs.Value;
        double peak = _heldAudioPeakDbfs.Value;
        AudioLevel = UiText.Format("AudioDbLevels", rms, peak);
        AudioRmsPercent = MapAudioLevelPercent(rms);
        AudioPeakPercent = MapAudioLevelPercent(peak);
        AudioVisualizationFrame = frame with
        {
            RmsDbfs = rms,
            PeakDbfs = peak
        };
    }

    private static double MapAudioLevelPercent(double dbfs) =>
        Math.Clamp((dbfs + 60) * 100d / 60d, 0, 100);

    private void ApplyOwnedLease(OperatorLeaseResponse lease)
    {
        ClearObservedOperatorActivity();
        _controlLeaseToken = lease.LeaseToken;
        _observedLease = new OperatorLeaseSummary(lease.ClientName, lease.ExpiresAtUtc);
        HasControl = true;
        NotifyObservedModeChanged();
        ControlState = UiText.Format(
            "ControlClientUntil",
            UiText.DescribeClientName(_controlClientName),
            lease.ExpiresAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture));
        RaiseCommandStates();
    }

    private void ApplyControlStatus(OperatorLeaseSummary? lease)
    {
        _observedLease = lease;
        bool isOwned = _controlLeaseToken is not null &&
            lease is not null &&
            string.Equals(lease.ClientName, _controlClientName, StringComparison.Ordinal);
        if (!isOwned && _controlLeaseToken is not null)
        {
            _controlLeaseToken = null;
            _controlLeaseGeneration++;
            _ownsActiveReceive = false;
            _ownsActiveTransmission = false;
        }

        HasControl = isOwned;
        ControlState = _handoffClaimToken is not null && !isOwned
            ? lease is null ? UiText.Get("HandoffWaiting") : UiText.Format("ControlHandoffAwaitingReply", UiText.DescribeClientName(lease.ClientName))
            : lease is null
            ? UiText.Get("OBSERVINGControlIsAvailable")
            : isOwned
                ? UiText.Format(
                    "ControlYouUntil",
                    lease.ExpiresAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture))
                : UiText.Format(
                    "ObservingControlledBy",
                    UiText.DescribeClientName(lease.ClientName),
                    lease.ExpiresAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture));
        RaiseCommandStates();
    }

    private async Task RenewControlLeaseAsync(
        int generation,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(DesktopLeaseRenewInterval, cancellationToken)
                    .ConfigureAwait(false);
                if (generation != _controlLeaseGeneration)
                {
                    return;
                }

                string? token = _controlLeaseToken;
                if (token is null)
                {
                    return;
                }

                OperatorLeaseResponse renewed = await _agent.RenewLeaseAsync(
                        token,
                        new RenewOperatorLeaseRequest(DesktopLeaseDurationSeconds),
                        cancellationToken)
                    .ConfigureAwait(false);
                _uiContext.Post(
                    static state =>
                    {
                        (MainWindowViewModel target, int expectedGeneration,
                            string expectedToken,
                            OperatorLeaseResponse lease) =
                            ((MainWindowViewModel, int, string, OperatorLeaseResponse))state!;
                        if (target._controlLeaseGeneration == expectedGeneration &&
                            string.Equals(
                            target._controlLeaseToken,
                            expectedToken,
                            StringComparison.Ordinal))
                        {
                            target.ApplyOwnedLease(lease);
                        }
                    },
                    (this, generation, token, renewed));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is HttpRequestException or
                InvalidDataException or InvalidOperationException)
            {
                _uiContext.Post(
                    static state =>
                    {
                        (MainWindowViewModel target, int expectedGeneration, string message) =
                            ((MainWindowViewModel, int, string))state!;
                        if (target._controlLeaseGeneration != expectedGeneration)
                        {
                            return;
                        }

                        target._controlLeaseToken = null;
                        target._controlLeaseGeneration++;
                        target._leaseRenewTask = null;
                        target._ownsActiveReceive = false;
                        target._ownsActiveTransmission = false;
                        target.HasControl = false;
                        target.ControlState = UiText.Get("OBSERVINGControlLeaseLost");
                        target.StatusMessage = UiText.Format("ControlLost", message);
                    },
                    (this, generation, UiText.DescribeFailure(exception)));
                return;
            }
        }
    }

    private async Task ReleaseControlLeaseCoreAsync(CancellationToken cancellationToken)
    {
        string? token = _controlLeaseToken;
        _controlLeaseToken = null;
        _controlLeaseGeneration++;
        HasControl = false;
        _ownsActiveReceive = false;
        _ownsActiveTransmission = false;
        if (token is not null)
        {
            await _agent.ReleaseLeaseAsync(token, cancellationToken).ConfigureAwait(true);
        }

        _observedLease = null;
        ControlState = UiText.Get("OBSERVINGControlIsAvailable");
        _leaseRenewTask = null;
        RaiseCommandStates();
    }

    private async Task WaitForHandoffClaimAsync(
        string claimToken,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested &&
                string.Equals(_handoffClaimToken, claimToken, StringComparison.Ordinal))
            {
                OperatorHandoffClaimResponse claim = await _agent
                    .ClaimOperatorHandoffAsync(claimToken, cancellationToken)
                    .ConfigureAwait(true);
                if (claim.State == OperatorHandoffState.Approved && claim.Lease is not null)
                {
                    _handoffClaimToken = null;
                    ApplyOwnedLease(claim.Lease);
                    int generation = ++_controlLeaseGeneration;
                    _leaseRenewTask = RenewControlLeaseAsync(generation, _lifetimeToken);
                    AddTimeline(UiText.Get("ControlHandoffConfirmedByThePreviousOperator"));
                    StatusMessage = UiText.Get("ControlTransferredToThisDesktop");
                    RaiseCommandStates();
                    _ = RefreshStatusFromEventAsync();
                    return;
                }

                if (claim.State is OperatorHandoffState.Denied or OperatorHandoffState.Expired)
                {
                    _handoffClaimToken = null;
                    StatusMessage = claim.State == OperatorHandoffState.Denied
                        ? UiText.Get("OBSERVINGControlHandoffRejected")
                        : UiText.Get("OBSERVINGHandoffRequestExpired");
                    ControlState = StatusMessage;
                    AddTimeline(
                        claim.State == OperatorHandoffState.Denied
                            ? UiText.Get("TheCurrentOperatorRejectedTheControlHandoff")
                            : UiText.Get("TheControlHandoffRequestExpiredWithoutConfirmation"));
                    RaiseCommandStates();
                    await RefreshStatusFromEventAsync().ConfigureAwait(true);
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Closing Desktop ends the wait without additional requests.
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or
            OperationCanceledException or JsonException)
        {
            _handoffClaimToken = null;
            ApplyControlStatus(_observedLease);
            StatusMessage = UiText.Format(
                "HandoffResultFailed",
                UiText.DescribeFailure(exception));
            AddTimeline(StatusMessage);
            RaiseCommandStates();
        }
        finally
        {
            _handoffClaimTask = null;
        }
    }

    private async Task ReviewOperatorHandoffAsync()
    {
        if (_controlLeaseToken is not string ownerToken)
        {
            _handoffReviewInFlight = false;
            return;
        }

        while (IsBusy && !_lifetime.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250)).ConfigureAwait(true);
            if (_controlLeaseToken is not string currentToken ||
                !string.Equals(currentToken, ownerToken, StringComparison.Ordinal))
            {
                _handoffReviewInFlight = false;
                return;
            }
        }

        if (_lifetime.IsCancellationRequested)
        {
            _handoffReviewInFlight = false;
            return;
        }

        try
        {
            OperatorHandoffSummary? handoff = await _agent
                .GetOperatorHandoffAsync(_lifetimeToken)
                .ConfigureAwait(true);
            if (handoff?.State != OperatorHandoffState.Pending ||
                string.Equals(
                    _reviewedHandoffRequestId,
                    handoff.RequestId,
                    StringComparison.Ordinal))
            {
                return;
            }

            _reviewedHandoffRequestId = handoff.RequestId;
            bool approved = _confirmControlHandoff(handoff);
            IsBusy = true;
            if (approved)
            {
                await _agent.ApproveOperatorHandoffAsync(
                        ownerToken,
                        new ResolveOperatorHandoffRequest(handoff.RequestId),
                        _lifetimeToken)
                    .ConfigureAwait(true);
                _controlLeaseToken = null;
                _controlLeaseGeneration++;
                _leaseRenewTask = null;
                _ownsActiveReceive = false;
                _ownsActiveTransmission = false;
                IsListening = false;
                HasControl = false;
                ApplyStatus(await _agent.GetStatusAsync(_lifetimeToken).ConfigureAwait(true));
                AddTimeline(UiText.Format("ControlTransferredTo", UiText.DescribeClientName(handoff.RequesterClientName)) + " " +
                    UiText.Get("AgentConfirmedSTOPRestore"));
            }
            else
            {
                await _agent.DenyOperatorHandoffAsync(
                        ownerToken,
                        new ResolveOperatorHandoffRequest(handoff.RequestId),
                        _lifetimeToken)
                    .ConfigureAwait(true);
                AddTimeline(UiText.Format("HandoffRefused", UiText.DescribeClientName(handoff.RequesterClientName)));
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // The window is closing.
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or
            OperationCanceledException or JsonException)
        {
            StatusMessage = UiText.Format(
                "HandoffFailed",
                UiText.DescribeFailure(exception));
            AddTimeline(StatusMessage);
        }
        finally
        {
            _handoffReviewInFlight = false;
            IsBusy = false;
            RaiseCommandStates();
        }
    }

    private void ApplyRadioCapabilities(string radioModelId, AgentHardwareSettings hardware)
    {
        bool isX6100 = radioModelId.Equals(
            "xiegu-x6100",
            StringComparison.OrdinalIgnoreCase);
        _textCwTransmitCapabilityEnabled =
            radioModelId.Equals("icom-ic7100", StringComparison.OrdinalIgnoreCase) ||
            radioModelId.Equals("virtual-cw", StringComparison.OrdinalIgnoreCase) ||
            radioModelId.Equals("training-radio", StringComparison.OrdinalIgnoreCase) ||
            radioModelId.Equals("simulator", StringComparison.OrdinalIgnoreCase) ||
            isX6100 && !string.IsNullOrWhiteSpace(hardware.CwAudioOutputDisplayName);
        RadioCapabilityNotice = isX6100
            ? UiText.Get(_textCwTransmitCapabilityEnabled ? "UsbCwReady" : "UsbCwSetup")
            : string.Empty;

        // Повторное чтение тех же возможностей не должно сбрасывать ввод через ComboBox.
        if (_x6100BandFilter == isX6100) return;
        _x6100BandFilter = isX6100;
        string? selectedBandName = SelectedBand?.Name;
        AvailableBands.Clear();
        foreach (CwBandRecommendation band in IaruRegion1CwBandCatalog.Bands)
        {
            if (!isX6100 || IsX6100ReceiveBand(band))
            {
                AvailableBands.Add(new BandSelectionItem(band));
            }
        }

        AvailableModes.Clear();
        foreach (AgentRadioMode mode in Enum.GetValues<AgentRadioMode>())
        {
            if (!isX6100 || mode != AgentRadioMode.Data)
            {
                AvailableModes.Add(mode);
            }
        }

        bool previousApplying = _applyingOperatingPreferences;
        _applyingOperatingPreferences = true;
        try
        {
            SelectedBand = AvailableBands.FirstOrDefault(
                    band => band.Name.Equals(selectedBandName, StringComparison.OrdinalIgnoreCase)) ??
                AvailableBands.FirstOrDefault(
                    static band => band.Name.Equals("20 m", StringComparison.OrdinalIgnoreCase)) ??
                AvailableBands.FirstOrDefault();
            if (!AvailableModes.Contains(SelectedMode))
            {
                SelectedMode = AgentRadioMode.Cw;
            }
        }
        finally
        {
            _applyingOperatingPreferences = previousApplying;
        }
        // Clearing AvailableModes temporarily clears the ComboBox selection.
        // The enum value itself can remain unchanged (usually Cw), so SetField
        // does not raise PropertyChanged and WPF cannot restore the visible item.
        OnPropertyChanged(nameof(SelectedMode));
        RaiseCommandStates();
    }

    private static bool IsX6100ReceiveBand(CwBandRecommendation band)
    {
        long start = band.CwStart.Hertz;
        long end = band.CwEnd.Hertz;
        return start >= 500_000 && end <= 30_000_000 ||
            start >= 50_000_000 && end <= 54_000_000;
    }

    private void ApplySettings(AgentSettingsResponse settings)
    {
        ApplyPresentationSettings(settings);
        ApplyRadioCapabilities(settings.RadioModelId, settings.Hardware);
        _hasConfiguredOperator = !string.IsNullOrWhiteSpace(settings.Operator?.Callsign);
        OperatorCallsign = settings.Operator?.Callsign ??
            UiText.Get("NotConfigured");
        OnPropertyChanged(nameof(HasConfiguredOperator));
        OperatorProfile? loadedProfile = settings.Operator is null
            ? null
            : new OperatorProfile(
                settings.Operator.Callsign,
                settings.Operator.Name,
                settings.Operator.Qth,
                settings.Operator.Locator,
                settings.Operator.Country,
                settings.Operator.City);
        bool profileChanged = loadedProfile != _operatorProfile;
        if (SupportsStationSession && loadedProfile?.Callsign != _operatorProfile?.Callsign)
            PreserveDraftBeforeOwnerChange();
        _operatorProfile = loadedProfile;
        if (!SupportsStationSession && !_cqRobotActive && (profileChanged || _qsoAssistant is null))
        {
            InitializeQsoAssistant();
        }
        else if (SelectedRunMode == AgentRunMode.AiRobot && profileChanged)
        {
            ResetAiPreviewSession();
        }

        AgentHardwareSettings hardware = settings.Hardware;
        _supportsHumanizedCwTiming = hardware.SupportsHumanizedCwTiming;
        OnPropertyChanged(nameof(CanEditCwTimingStyle));
        OnPropertyChanged(nameof(CwTimingStyleDisplay));
        OnPropertyChanged(nameof(CwStyleSummary));
        OnPropertyChanged(nameof(EffectiveUseHumanizedCwTiming));
        _maximumRfPowerLevelsByBand = (hardware.TransmitBandPowerLimits ?? [])
            .ToDictionary(
                static limit => limit.BandName,
                static limit => limit.MaximumRfPowerLevel,
                StringComparer.OrdinalIgnoreCase);
        NotifyTransmitPowerLimitChanged();
        HardwareConfiguration = hardware.PortName is null
            ? UiText.Get("CATIsNotConfigured")
            : $"{hardware.PortName} · {hardware.BaudRate} · " +
                (hardware.HasSavedAudioInput
                    ? UiText.Get("UsbAudioSaved")
                    : UiText.Get("AudioIsNotConfigured"));
    }

    private ConfigureReceiveRequest ParseReceiveConfiguration()
    {
        if (!long.TryParse(
                FrequencyText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out long frequency) || frequency is < 100_000 or > 500_000_000)
        {
            throw new ArgumentException(UiText.Get("FrequencyMustBeAnIntegerFromN100000ToN500000000Hz"));
        }

        if (!int.TryParse(
                SquelchText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int squelch) || squelch is < 0 or > 255)
        {
            throw new ArgumentException(UiText.Get("SQLMustBeAnIntegerFromN0ToN255"));
        }

        return new ConfigureReceiveRequest(frequency, SelectedMode, Filter: 1, squelch);
    }

    private CwSendPreview ParseSendPreview()
    {
        ConfigureReceiveRequest receive = ParseReceiveConfiguration();
        RadioFrequency frequency = new(receive.FrequencyHz);
        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency);
        if (band is null || frequency < band.CwStart || frequency > band.CwEnd)
        {
            throw new ArgumentException(
                UiText.Get("TransmissionIsAllowedOnlyInsideTheSelectedBandSListedCWSegment"));
        }

        string text = TransmitText.Trim().ToUpperInvariant();
        if (text.Length is < 1 or > AgentProtocol.MaximumConfirmedCwCharacters)
        {
            throw new ArgumentException(UiText.Format(
                "CwTextLength",
                AgentProtocol.MaximumConfirmedCwCharacters));
        }

        if (!int.TryParse(
                TransmitWpmText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int preferredWordsPerMinute) || preferredWordsPerMinute is < 6 or > 48)
        {
            throw new ArgumentException(UiText.Get("SpeedMustBeAnIntegerFromN6ToN48WPM"));
        }

        if (!int.TryParse(
                TransmitPowerText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int preferredPower) || preferredPower is < 0 or >
            TransmitPowerLimitPolicy.FullScaleRfPowerLevel)
        {
            throw new ArgumentException(
                UiText.Get("PowerMustBeBetweenN0AndN255TheStationProfileIsApplied"));
        }

        int wordsPerMinute = EffectiveTransmitWpm;
        int power = Math.Min(preferredPower, GetProfileMaximumRfPowerLevel(band.Name));

        int timingSeed = EffectiveUseHumanizedCwTiming
            ? Random.Shared.Next(1, int.MaxValue)
            : 0;
        MorseKeyingPlan plan = HumanizedCwKeyingPlanner.Create(
            text,
            wordsPerMinute,
            EffectiveUseHumanizedCwTiming,
            timingSeed);
        if (plan.TotalDuration >
            TimeSpan.FromSeconds(AgentProtocol.MaximumConfirmedCwDurationSeconds))
        {
            throw new ArgumentException(UiText.Format(
                "CwMaximumDuration",
                AgentProtocol.MaximumConfirmedCwDurationSeconds));
        }
        return new CwSendPreview(
            plan.Text,
            receive.FrequencyHz,
            wordsPerMinute,
            power,
            plan.TotalDuration,
            EffectiveUseHumanizedCwTiming,
            timingSeed);
    }

    private CqRobotArmPreview ParseCqRobotPreview()
    {
        if (SelectedRunMode != AgentRunMode.QsoRobot)
        {
            throw new ArgumentException(UiText.Get("SelectQSORobotModeFirst"));
        }

        if (!long.TryParse(
                FrequencyText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out long frequencyHz))
        {
            throw new ArgumentException(UiText.Get("QSORobotFrequencyMustBeSpecifiedInHz"));
        }

        RadioFrequency frequency = new(frequencyHz);
        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency);
        if (band is null || frequency < band.CwStart || frequency > band.CwEnd)
        {
            throw new ArgumentException(UiText.Get("CQRobotIsAllowedOnlyInsideTheListedCWSegment"));
        }

        if (!int.TryParse(TransmitWpmText, out int preferredWpm) ||
            preferredWpm is < 6 or > 48 ||
            !int.TryParse(TransmitPowerText, out int preferredPower) ||
            preferredPower is < 0 or > TransmitPowerLimitPolicy.FullScaleRfPowerLevel ||
            !int.TryParse(CqMaximumCallsText, out int calls) || calls is < 1 or > 3 ||
            !int.TryParse(CqQuietSecondsText, out int quiet) || quiet is < 0 or > 3_600 ||
            !int.TryParse(CqReplySecondsText, out int reply) || reply is < 5 or > 120 ||
            !int.TryParse(CqCycleSecondsText, out int cycle) || cycle is < 5 or > 7_200 ||
            !int.TryParse(CqSessionSecondsText, out int session) || session is < 30 or
                > AgentProtocol.MaximumQsoRobotSessionDurationSeconds)
        {
            throw new ArgumentException(UiText.Get("CqRobotLimits"));
        }


        int wpm = EffectiveTransmitWpm;
        int power = Math.Min(preferredPower, GetProfileMaximumRfPowerLevel(band.Name));

        return new CqRobotArmPreview(
            frequencyHz,
            wpm,
            power,
            SelectedQsoRobotStrategy.InitiateCq,
            calls,
            quiet,
            reply,
            cycle,
            session,
            EffectiveUseHumanizedCwTiming,
            EffectiveUseHumanizedCwTiming ? Random.Shared.Next(1, int.MaxValue) : 0);
    }

    private AiRobotArmPreview ParseAiRobotPreview(string providerDisplayName)
    {
        if (SelectedRunMode != AgentRunMode.AiRobot)
        {
            throw new ArgumentException(UiText.Get("SelectAIRobotModeFirst"));
        }

        if (!long.TryParse(FrequencyText, NumberStyles.None, CultureInfo.InvariantCulture,
                out long frequencyHz) ||
            !int.TryParse(TransmitWpmText, NumberStyles.None, CultureInfo.InvariantCulture,
                out int preferredWordsPerMinute) ||
            !int.TryParse(TransmitPowerText, NumberStyles.None, CultureInfo.InvariantCulture,
                out int preferredPower) ||
            !int.TryParse(AiRobotSessionSecondsText, NumberStyles.None,
                CultureInfo.InvariantCulture, out int sessionSeconds) ||
            !int.TryParse(AiRobotMaximumMessagesText, NumberStyles.None,
                CultureInfo.InvariantCulture, out int maximumMessages) ||
            !int.TryParse(AiRobotMaximumCqCallsText, NumberStyles.None,
                CultureInfo.InvariantCulture, out int maximumCqCalls) ||
            !int.TryParse(AiRobotQuietSecondsText, NumberStyles.None,
                CultureInfo.InvariantCulture, out int quietSeconds) ||
            !int.TryParse(AiRobotReplySecondsText, NumberStyles.None,
                CultureInfo.InvariantCulture, out int replySeconds) ||
            !int.TryParse(AiRobotCycleSecondsText, NumberStyles.None,
                CultureInfo.InvariantCulture, out int cycleSeconds))
        {
            throw new ArgumentException(UiText.Get("CheckFrequencyWPMPOWERAndAIRobotParameters"));
        }

        RadioFrequency frequency = new(frequencyHz);
        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency);
        string? remoteCallsign = string.IsNullOrWhiteSpace(AiRobotRemoteCallsignText)
            ? null
            : AiRobotRemoteCallsignText.Trim().ToUpperInvariant();
        if (band is null || frequency < band.CwStart || frequency > band.CwEnd ||
            preferredWordsPerMinute is < 6 or > 48 ||
            preferredPower is < 0 or > TransmitPowerLimitPolicy.FullScaleRfPowerLevel ||
            sessionSeconds is < 30 or > AgentProtocol.MaximumQsoRobotSessionDurationSeconds ||
            maximumMessages < 1 || maximumMessages > AiSessionMessageLimit ||
            maximumCqCalls is < 1 or > 3 ||
            quietSeconds is < 0 or > 3_600 ||
            replySeconds is < 5 or > 120 ||
            cycleSeconds is < 5 or > 7_200 ||
            (SelectedAiRobotStrategy.InitiateCq && remoteCallsign is not null) ||
            (remoteCallsign is not null &&
                (remoteCallsign.Length is < 3 or > 16 ||
                 remoteCallsign.Any(static character =>
                     !char.IsAsciiLetterOrDigit(character) && character != '/'))))
        {
            throw new ArgumentException(UiText.Format("AiRobotLimits", AiSessionMessageLimit));
        }


        int wordsPerMinute = EffectiveTransmitWpm;
        int power = Math.Min(preferredPower, GetProfileMaximumRfPowerLevel(band.Name));

        return new AiRobotArmPreview(
            frequencyHz,
            wordsPerMinute,
            power,
            remoteCallsign,
            sessionSeconds,
            maximumMessages,
            providerDisplayName,
            EffectiveUseHumanizedCwTiming,
            EffectiveUseHumanizedCwTiming ? Random.Shared.Next(1, int.MaxValue) : 0,
            SelectedAiRobotStrategy.InitiateCq,
            maximumCqCalls,
            quietSeconds,
            replySeconds,
            cycleSeconds);
    }

    private void InitializeQsoAssistant()
    {
        if (SupportsStationSession) return;
        if (_operatorProfile is null)
        {
            _qsoAssistant = null;
            ClearQsoState(
                UiText.Get("ProfileNotConfigured"),
                UiText.Get("SaveTheOperatorCallsignBeforeEnablingSemiAutomaticMode"));
            return;
        }

        _qsoAssistant = new StandardQsoAssistant(_operatorProfile, allowDirectedStart: true, requireTurnEnd: true);
        _qsoInterrupted = false;
        _qsoTrafficHistory.Clear();
        _pendingQsoSuggestion = null;
        _qsoLogged = false;
        _qsoStartedAtUtc = null;
        _qsoReceiveBuffer = string.Empty;
        HideQsoCompletion();
        QsoPhaseText = UiText.Get("AwaitingCq");
        QsoRemoteCallsign = "—";
        QsoExplanation =
            UiText.Get("SemiListeningHint");
    }

    public void PrepareQsoFromTraffic(OperatorTrafficItem traffic)
    {
        ArgumentNullException.ThrowIfNull(traffic);
        if (!traffic.IsReceived)
        {
            StatusMessage = UiText.Get("AReplyCanBePreparedOnlyFromAReceivedMessage");
            return;
        }

        if (SupportsStationSession) { _ = PrepareServerQsoAsync(traffic); return; }

        SelectedRunMode = AgentRunMode.SemiAutomatic;
        if (_qsoAssistant is null) InitializeQsoAssistant();
        ProcessQsoText(
            traffic.Text,
            traffic.Timestamp);
        StatusMessage = _pendingQsoSuggestion is null
            ? QsoExplanation
            : UiText.Get("TheReplyIsPreparedInTheTransmitFieldReviewItBeforeSending");
    }

    public void NotifyTrafficCopied(OperatorTrafficItem traffic)
    {
        ArgumentNullException.ThrowIfNull(traffic);
        StatusMessage = UiText.Format("TrafficCopied", traffic.DirectionText);
    }

    private void ProcessQsoText(
        string text,
        DateTimeOffset receivedAtUtc,
        WorkedBeforeMatch? workedBefore = null)
    {
        if (SupportsStationSession) return;
        if (!HasControl && _observedOperatorActivity?.Presentation is not null) return;
        if (SelectedRunMode == AgentRunMode.AiRobot)
        {
            if (_qsoAssistant is not null)
            {
                _pendingQsoSuggestion = _qsoAssistant.ProcessReceived(AppendQsoReceiveFragment(text));
                if (_pendingQsoSuggestion is not null)
                {
                    _qsoStartedAtUtc ??= receivedAtUtc;
                    _qsoReceiveBuffer = string.Empty;
                }
            }
            // The armed AI robot has its own event consumer and transmission loop.
            // Preview is only for the idle, operator-confirmed workflow.
            if (!_aiRobotActive)
            {
                ProcessAiPreviewText(text);
            }
            return;
        }

        if (_cqRobotActive || _qsoAssistant is null)
        {
            return;
        }

        try
        {
            string combinedText = AppendQsoReceiveFragment(text);
            QsoSuggestion? suggestion = _qsoAssistant.Phase == QsoPhase.Completed
                ? _qsoAssistant.PrepareClosingRepeat(combinedText)
                : _qsoAssistant.ProcessReceived(combinedText);
            if (suggestion is null)
            {
                QsoExplanation = _qsoAssistant.Phase switch
                {
                    QsoPhase.Listening =>
                        UiText.Get("FragmentReceivedButAConfidentCQWithAValidCallsignHasNot"),
                    QsoPhase.AwaitingCallAnswer =>
                        UiText.Get("FragmentReceivedButAReplyContainingBothCallsignsHasNotBeenRecognized"),
                    QsoPhase.AwaitingExchange =>
                        UiText.Get("FragmentReceivedButAnAddressedRSTExchangeHasNotBeenRecognizedYet"),
                    QsoPhase.AwaitingClosing =>
                        UiText.Get("FragmentReceivedButAddressedTUN73OrSKHasNotBeenRecognized"),
                    _ => QsoExplanation
                };
                return;
            }

            if (suggestion == _pendingQsoSuggestion)
            {
                return;
            }

            _pendingQsoSuggestion = suggestion;
            _qsoInterrupted = false;
            _qsoReceiveBuffer = string.Empty;
            if (suggestion.Kind != QsoSuggestionKind.CloseQso || !_qsoLogged)
            {
                HideQsoCompletion();
            }
            bool qsoJustStarted = _qsoStartedAtUtc is null;
            _qsoStartedAtUtc ??= receivedAtUtc.ToUniversalTime();
            if (SelectedRunMode == AgentRunMode.SemiAutomatic) TransmitText = suggestion.Text;
            QsoRemoteCallsign = suggestion.RemoteCallsign;
            if (qsoJustStarted)
            {
                QsoStarted?.Invoke(new QsoLifecycleNotification(
                    _qsoStartedAtUtc.Value,
                    suggestion.RemoteCallsign,
                    _confirmedRadioFrequencyHz));
            }
            QsoPhaseText = FormatQsoPhase(_qsoAssistant.Phase);
            if (qsoJustStarted && workedBefore?.IsWorkedBefore == true)
            {
                QsoExplanation = UiText.Format(
                    "SemiWorkedBeforeWarning",
                    workedBefore.Callsign,
                    workedBefore.BandName);
                AddTimeline(UiText.Format(
                    "SemiWorkedBeforeTimeline",
                    workedBefore.Callsign,
                    workedBefore.BandName));
            }
            else
            {
                QsoExplanation =
                    suggestion.Kind == QsoSuggestionKind.CloseQso && _qsoLogged
                        ? UiText.Get("RepeatedClosingDetected")
                        : DescribeQsoSuggestion(suggestion);
                AddTimeline(UiText.Get("SemiReplyPrepared"));
            }
        }
        catch (ArgumentException exception)
        {
            QsoExplanation = UiText.Format(
                "QsoAssistantRejectedFragment",
                UiText.DescribeFailure(exception));
        }
    }

    private void ProcessAiPreviewText(string text)
    {
        if (_operatorProfile is null)
        {
            QsoPhaseText = UiText.Get("ProfileNotConfigured");
            QsoExplanation = UiText.Get("SaveTheOperatorCallsignBeforeAIPreview");
            return;
        }

        AiProviderDescriptor descriptor;
        try
        {
            descriptor = AiProviderCatalog.GetRequired(_aiSettings.ProviderId);
        }
        catch (ArgumentException exception)
        {
            QsoPhaseText = UiText.Get("AiPreviewUnavailable");
            QsoExplanation = UiText.DescribeFailure(exception);
            return;
        }

        if (descriptor.Protocol != AiProviderProtocol.Offline &&
            !_aiSettings.PreviewEnabled)
        {
            QsoPhaseText = UiText.Get("AiPreviewBlocked");
            QsoExplanation =
                UiText.Get("PermissionToSendAddressedCWTextToTheProviderIsOff");
            return;
        }

        string combinedText = AppendQsoReceiveFragment(text);
        string? remoteCallsign = _aiRemoteCallsign;
        if (remoteCallsign is null &&
            !CqMessageParser.TryGetRemoteStation(
                combinedText,
                _operatorProfile.Callsign,
                out remoteCallsign))
        {
            return;
        }

        if (!CqMessageParser.ContainsCallsign(combinedText, _operatorProfile.Callsign) ||
            !CqMessageParser.ContainsCallsign(combinedText, remoteCallsign!) ||
            _aiPreviewInFlight)
        {
            return;
        }

        _qsoReceiveBuffer = string.Empty;
        _aiPreviewInFlight = true;
        QsoPhaseText = UiText.Get("AiPreviewProcessing");
        QsoRemoteCallsign = remoteCallsign!;
        QsoExplanation = UiText.Get("OnlyAnEditableSuggestionIsGeneratedTXIsNotInvoked");
        _ = GenerateAiPreviewAsync(combinedText, remoteCallsign!, EffectiveTransmitWpm);
    }

    private async Task GenerateAiPreviewAsync(
        string receivedText,
        string remoteCallsign,
        int wordsPerMinute)
    {
        long sessionVersion = _aiSessionVersion;
        try
        {
            if (_operatorProfile is null || SelectedRunMode != AgentRunMode.AiRobot)
            {
                return;
            }

            if (_aiRobotSession is null ||
                !string.Equals(
                    _aiRemoteCallsign,
                    remoteCallsign,
                    StringComparison.OrdinalIgnoreCase))
            {
                ResetAiPreviewSession();
                _aiPreviewInFlight = true;
                sessionVersion = _aiSessionVersion;
                string expectedCredentialId = WindowsCredentialManagerAiStore.BuildCredentialId(
                    _aiSettings.ProviderId);
                if (_aiSettings.CredentialId is not null &&
                    !_aiSettings.CredentialId.Equals(
                        expectedCredentialId,
                        StringComparison.Ordinal))
                {
                    throw new AiProviderException(
                        "credential_reference_invalid",
                        UiText.Get("TheAICredentialReferenceDoesNotMatchTheSelectedProvider"));
                }

                string? credential = _aiSettings.CredentialId is null
                    ? null
                    : _aiCredentialStore.Read(expectedCredentialId);
                _aiProviderHandle = _aiProviderFactory.Create(
                    new AiProviderClientOptions(
                        _aiSettings.ProviderId,
                        _aiSettings.Model,
                        _aiSettings.Endpoint,
                        credential,
                        _aiSettings.GigaChatScope));
                _aiRemoteCallsign = remoteCallsign;
                _aiRobotSession = new AiRobotSession(
                    _operatorProfile,
                    remoteCallsign,
                    _aiProviderHandle.Provider,
                    new AiOperatorDisclosure(
                        _aiSettings.ShareName,
                        _aiSettings.ShareQth,
                        _aiSettings.ShareLocator,
                        _aiSettings.ShareCountry,
                        _aiSettings.ShareCity),
                    options: new AiRobotSessionOptions
                    {
                        MaximumHistoryTurns = _aiSettings.MaximumHistoryTurns
                    });
            }

            AiRobotStepResult result = await _aiRobotSession.ProcessReceivedAsync(
                    receivedText,
                    wordsPerMinute,
                    _lifetimeToken)
                .ConfigureAwait(true);
            if (SelectedRunMode != AgentRunMode.AiRobot)
            {
                return;
            }

            if (sessionVersion != _aiSessionVersion)
            {
                return;
            }

            if (result.Decision.Allowed && result.Decision.Message is not null)
            {
                TransmitText = result.Decision.Message;
                QsoPhaseText = UiText.Get("AiPreviewReady");
                QsoExplanation = UiText.Get("AiReviewBeforeSend") + " " + UiText.Get("SendDraftHint");
            }
            else
            {
                QsoPhaseText = UiText.Get("AiPreviewRejected");
                QsoExplanation = UiText.Format(
                    "LocalPolicyNoTxText",
                    DescribeAiPolicyDecision(result.Decision.Code));
            }

            AddTimeline(UiText.Format("AiPreviewAudit", result.Audit.ProviderId,
                result.Audit.ReceivedCharacters, result.Audit.ReplyCharacters,
                UiText.Get(result.Decision.Allowed ? "AiPreviewReady" : "AiPreviewRejected")));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // Closing the application cancels AI preview without fallback or TX.
        }
        catch (Exception exception) when (exception is InvalidDataException or
            InvalidOperationException or ArgumentException or IOException)
        {
            if (SelectedRunMode == AgentRunMode.AiRobot &&
                sessionVersion == _aiSessionVersion)
            {
                QsoPhaseText = UiText.Get("AiPreviewUnavailable");
                QsoExplanation = UiText.DescribeFailure(exception);
            }
        }
        finally
        {
            if (sessionVersion == _aiSessionVersion)
            {
                _aiPreviewInFlight = false;
            }
        }
    }

    private void ResetAiPreviewSession()
    {
        _aiSessionVersion++;
        _aiRobotSession = null;
        _aiRemoteCallsign = null;
        _aiProviderHandle?.Dispose();
        _aiProviderHandle = null;
        _aiPreviewInFlight = false;
    }

    private async Task CompleteQsoStepAsync(
        string leaseToken,
        CwSendPreview preview,
        CancellationToken cancellationToken)
    {
        if (_qsoAssistant is null)
        {
            return;
        }

        if (_pendingQsoSuggestion is null)
        {
            if (_qsoAssistant.TryRegisterTransmittedCq(preview.Text))
            {
                _qsoStartedAtUtc ??= DateTimeOffset.UtcNow;
                QsoPhaseText = FormatQsoPhase(_qsoAssistant.Phase);
                QsoRemoteCallsign = "—";
                QsoExplanation =
                    UiText.Get("CQSentManuallyListeningForAReplyContainingBothCallsigns");
                AddTimeline(
                    UiText.Get("SemiAutomaticModeRecognizedTheManuallySentCQAndIsWaitingFor"));
            }

            return;
        }

        QsoSuggestion sentSuggestion = _pendingQsoSuggestion;
        if (!_qsoAssistant.MatchesPendingPurpose(preview.Text))
        {
            QsoExplanation = UiText.Get("QsoCustomMessageSent");
            return;
        }
        bool repeatedClosing =
            sentSuggestion.Kind == QsoSuggestionKind.CloseQso && _qsoLogged;
        if (sentSuggestion.Kind == QsoSuggestionKind.CloseQso &&
            !_qsoLogged &&
            _qsoStartedAtUtc is DateTimeOffset startedAtUtc)
        {
            try
            {
                AgentLogbookEntry logged = await _agent.AppendQsoLogAsync(
                        leaseToken,
                        new AppendQsoLogRequest(
                            startedAtUtc,
                            sentSuggestion.RemoteCallsign,
                            preview.FrequencyHz,
                            _qsoAssistant.SentRst,
                            _qsoAssistant.ReceivedRst),
                        cancellationToken)
                    .ConfigureAwait(true);
                RegisterLoggedQso(logged);
                _qsoLogged = true;
                AddTimeline(UiText.Get("CompletedQSOAddedToThePrivateADIFLog"));
            }
            catch (Exception exception) when (exception is HttpRequestException or
                InvalidDataException or InvalidOperationException)
            {
                AddTimeline(UiText.Format("AdifWriteError", UiText.DescribeFailure(exception)));
            }
        }

        _qsoAssistant.ConfirmSent(sentSuggestion, preview.Text);
        _qsoInterrupted = false;
        _pendingQsoSuggestion = null;
        QsoPhaseText = FormatQsoPhase(_qsoAssistant.Phase);
        QsoExplanation = _qsoAssistant.Phase switch
        {
            QsoPhase.AwaitingCallAnswer =>
                UiText.Get("CQSentListeningForAReplyAddressedToYourCallsign"),
            QsoPhase.AwaitingExchange => UiText.Get("CQReplySentWaitingForAnExchangeAddressedToYourCallsign"),
            QsoPhase.AwaitingClosing => UiText.Get("ExchangeSentWaitingForTUN73OrSK"),
            QsoPhase.Completed => UiText.Get("QSOCompletedResetTheScenarioAndWaitForTheNextCQ"),
            _ => UiText.Get("WaitingForTheNextReceivedFragment")
        };
        if (_qsoAssistant.Phase == QsoPhase.Completed)
        {
            TransmitText = string.Empty;
            ShowQsoCompletion(
                sentSuggestion.RemoteCallsign,
                repeatedClosing
                    ? UiText.Get("RepeatedClosingSentStillListening")
                    : _qsoLogged
                        ? UiText.Get("QsoCompletionLoggedDetail")
                        : UiText.Get("QsoCompletionNotLoggedDetail"));
        }
    }

    private void ClearQsoState(string phase, string explanation)
    {
        _qsoAssistant = null;
        _pendingQsoSuggestion = null;
        _qsoLogged = false;
        _qsoStartedAtUtc = null;
        _qsoReceiveBuffer = string.Empty;
        HideQsoCompletion();
        QsoPhaseText = phase;
        QsoRemoteCallsign = "—";
        QsoExplanation = explanation;
    }

    private void ShowQsoCompletion(string? remoteCallsign, string detail)
    {
        IsQsoCompletionVisible = true;
        QsoCompletionTitle = string.IsNullOrWhiteSpace(remoteCallsign)
            ? UiText.Get("QsoCompletionBannerTitle")
            : UiText.Format("QsoCompletionBannerTitleWithCallsign", remoteCallsign);
        QsoCompletionDetail = detail;
    }

    private void HideQsoCompletion()
    {
        IsQsoCompletionVisible = false;
        QsoCompletionTitle = string.Empty;
        QsoCompletionDetail = string.Empty;
    }

    private string AppendQsoReceiveFragment(string text)
    {
        string fragment = string.Join(
            ' ',
            text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        _qsoReceiveBuffer = string.IsNullOrEmpty(_qsoReceiveBuffer)
            ? fragment
            : $"{_qsoReceiveBuffer} {fragment}";
        if (_qsoReceiveBuffer.Length <= MaximumQsoReceiveBufferCharacters)
        {
            return _qsoReceiveBuffer;
        }

        int start = _qsoReceiveBuffer.Length - MaximumQsoReceiveBufferCharacters;
        int nextSpace = _qsoReceiveBuffer.IndexOf(' ', start);
        _qsoReceiveBuffer = nextSpace >= 0
            ? _qsoReceiveBuffer[(nextSpace + 1)..]
            : _qsoReceiveBuffer[^MaximumQsoReceiveBufferCharacters..];
        return _qsoReceiveBuffer;
    }

    private static string DescribeQsoSuggestion(QsoSuggestion suggestion) =>
        UiText.Get(suggestion.Kind switch
        {
            QsoSuggestionKind.CallCq => "QsoSuggestionCallCq",
            QsoSuggestionKind.AnswerCq => "QsoSuggestionAnswerCq",
            QsoSuggestionKind.SendExchange => "QsoSuggestionSendExchange",
            QsoSuggestionKind.CloseQso => "QsoSuggestionCloseQso",
            _ => "ReplyToTheReceivedTextPrepared"
        });

    private static string FormatQsoPhase(QsoPhase phase) => phase switch
    {
        QsoPhase.Listening => UiText.Get("AwaitingCq"),
        QsoPhase.AwaitingCqTransmissionConfirmation => UiText.Get("CQPrepared"),
        QsoPhase.AwaitingCallAnswer => UiText.Get("AwaitingCqReply"),
        QsoPhase.AwaitingCallReplyConfirmation => UiText.Get("CQReplyPrepared"),
        QsoPhase.AwaitingExchange => UiText.Get("WaitingForExchange"),
        QsoPhase.AwaitingExchangeConfirmation => UiText.Get("ExchangePrepared"),
        QsoPhase.AwaitingClosing => UiText.Get("WaitingForClosing"),
        QsoPhase.AwaitingClosingConfirmation => UiText.Get("ClosingPrepared"),
        QsoPhase.Completed => UiText.Get("QSOCompleted"),
        _ => phase.ToString()
    };

    private async Task<SendCwResponse> SendWithWatchdogAsync(
        string leaseToken,
        SendCwRequest request,
        CwSendPreview preview,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource transmission =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        TimeSpan deadline = preview.EstimatedDuration + _transmissionSafetyMargin;
        Stopwatch stopwatch = Stopwatch.StartNew();
        PrepareTransmitVisualization(
            preview.Text,
            preview.WordsPerMinute,
            preview.HumanizedTiming,
            preview.TimingSeed);
        TransmitState = UiText.Format(
            "TxControlEstimate",
            preview.EstimatedDuration.TotalSeconds,
            deadline.TotalSeconds);
        Task<SendCwResponse> sendTask = _agent.SendCwAsync(
            leaseToken,
            request,
            transmission.Token);

        while (!sendTask.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan remaining = deadline - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                transmission.Cancel();
                await _agent.StopAsync(CancellationToken.None).ConfigureAwait(true);
                try
                {
                    await sendTask.ConfigureAwait(true);
                }
                catch (Exception exception) when (exception is OperationCanceledException or
                    HttpRequestException)
                {
                    // The watchdog already requested an independent STOP; the original HTTP operation was cancelled.
                }

                throw new TimeoutException(
                    UiText.Get("TXWatchdogExceededTheEstimatedDeadlineAndRequestedSTOPRestore"));
            }

            TransmitState = UiText.Format(
                "TxControlElapsed",
                stopwatch.Elapsed.TotalSeconds,
                remaining.TotalSeconds);
            TimeSpan interval = remaining < TimeSpan.FromMilliseconds(250)
                ? remaining
                : TimeSpan.FromMilliseconds(250);
            await Task.WhenAny(
                    sendTask,
                    Task.Delay(interval, cancellationToken))
                .ConfigureAwait(true);
        }

        return await sendTask.ConfigureAwait(true);
    }

    private void PrepareTransmitVisualization(
        string text,
        int wordsPerMinute,
        bool? humanizedTiming = null,
        int timingSeed = 0)
    {
        lock (_transmitVisualizationSync)
        {
            _transmitAnimationVersion++;
            _isTransmitAnimationRunning = false;
            _isTransmitHardwareStartPending = true;
            _transmitVisualizationPlan = CwTransmitVisualizationPlan.Create(
                text,
                wordsPerMinute,
                humanizedTiming ?? EffectiveUseHumanizedCwTiming,
                timingSeed);
            IsTransmitLiveActive = false;
            TransmitLiveState = UiText.Get("PREPARINGTXWaitingForHardwareConfirmation");
            ApplyIdleTransmitVisualization(_transmitVisualizationPlan);
        }
    }

    internal void StartTransmitVisualizationFromHardware(TimeSpan elapsedOffset = default)
    {
        CwTransmitVisualizationPlan plan;
        long version;
        lock (_transmitVisualizationSync)
        {
            if (!_isTransmitHardwareStartPending ||
                _transmitVisualizationPlan is not { } preparedPlan ||
                _isTransmitAnimationRunning)
            {
                return;
            }

            plan = preparedPlan;
            _isTransmitHardwareStartPending = false;
            _isTransmitAnimationRunning = true;
            IsTransmitLiveActive = true;
            version = ++_transmitAnimationVersion;
            TransmitLiveState = UiText.Get("TXONAIR");
        }

        _ = RunTransmitVisualizationAsync(plan, version, elapsedOffset);
    }

    private async Task RunTransmitVisualizationAsync(
        CwTransmitVisualizationPlan plan,
        long version,
        TimeSpan elapsedOffset)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                TimeSpan elapsed = stopwatch.Elapsed + elapsedOffset;
                lock (_transmitVisualizationSync)
                {
                    if (version != _transmitAnimationVersion)
                    {
                        return;
                    }

                    if (elapsed >= plan.TotalDuration)
                    {
                        break;
                    }

                    ApplyTransmitVisualizationFrameCore(plan, elapsed);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(40), _lifetimeToken)
                    .ConfigureAwait(true);
            }

            lock (_transmitVisualizationSync)
            {
                if (version != _transmitAnimationVersion)
                {
                    return;
                }

                ApplyTransmitVisualizationFrameCore(plan, plan.TotalDuration);
                _isTransmitAnimationRunning = false;
                TransmitLiveState = UiText.Get("CWSEQUENCECOMPLETEWaitingForRX");
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // Closing the GUI cancels only the visualization; Agent performs STOP/restore independently.
        }
    }

    internal void ApplyTransmitVisualizationFrame(TimeSpan elapsed)
    {
        lock (_transmitVisualizationSync)
        {
            if (_transmitVisualizationPlan is not { } plan)
            {
                return;
            }

            ApplyTransmitVisualizationFrameCore(plan, elapsed);
        }
    }

    private void ApplyTransmitVisualizationFrameCore(
        CwTransmitVisualizationPlan plan,
        TimeSpan elapsed)
    {
        CwTransmitVisualizationFrame frame = plan.GetFrame(elapsed);
        TransmitTextCompleted = frame.TextCompleted;
        TransmitTextCurrent = frame.TextCurrent;
        TransmitTextPending = frame.TextPending;
        TransmitMorseCompleted = frame.MorseCompleted;
        TransmitMorseCurrent = frame.MorseCurrent;
        TransmitMorsePending = frame.MorsePending;
        TransmitProgressPercent = frame.ProgressPercent;
        TransmitProgressTime =
            $"{frame.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture)} / " +
            $"{frame.TotalDuration.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture)} s";
    }

    private void CompleteTransmitVisualization(string state)
    {
        lock (_transmitVisualizationSync)
        {
            _transmitAnimationVersion++;
            _isTransmitAnimationRunning = false;
            _isTransmitHardwareStartPending = false;
            if (_transmitVisualizationPlan is CwTransmitVisualizationPlan plan)
            {
                ApplyTransmitVisualizationFrameCore(plan, plan.TotalDuration);
            }

            TransmitLiveState = state;
            IsTransmitLiveActive = false;
        }
    }

    private void StopTransmitVisualization(string state)
    {
        lock (_transmitVisualizationSync)
        {
            if (_transmitVisualizationPlan is null)
            {
                return;
            }

            _transmitAnimationVersion++;
            _isTransmitAnimationRunning = false;
            _isTransmitHardwareStartPending = false;
            TransmitLiveState = state;
            IsTransmitLiveActive = false;
        }
    }

    private void UpdateIdleTransmitVisualization()
    {
        if (string.IsNullOrWhiteSpace(TransmitText))
        {
            _transmitVisualizationPlan = null;
            TransmitTextCompleted = string.Empty;
            TransmitTextCurrent = string.Empty;
            TransmitTextPending = "—";
            TransmitMorseCompleted = string.Empty;
            TransmitMorseCurrent = string.Empty;
            TransmitMorsePending = "—";
            TransmitProgressPercent = 0;
            TransmitProgressTime = "—";
            TransmitLiveState = UiText.Get("RXNOTTRANSMITTING");
            return;
        }

        try
        {
            CwTransmitVisualizationPlan plan = CwTransmitVisualizationPlan.Create(
                TransmitText,
                ParseTransmitWpmForVisualization(),
                EffectiveUseHumanizedCwTiming);
            _transmitVisualizationPlan = plan;
            ApplyIdleTransmitVisualization(plan);
            TransmitLiveState = UiText.Get("RXNOTTRANSMITTING");
        }
        catch (ArgumentException)
        {
            _transmitVisualizationPlan = null;
            TransmitTextCompleted = string.Empty;
            TransmitTextCurrent = string.Empty;
            TransmitTextPending = TransmitText;
            TransmitMorseCompleted = string.Empty;
            TransmitMorseCurrent = string.Empty;
            TransmitMorsePending = "—";
            TransmitProgressPercent = 0;
            TransmitProgressTime = "—";
            TransmitLiveState = UiText.Get("RXTEXTNOTREADY");
        }
    }

    private void ApplyIdleTransmitVisualization(CwTransmitVisualizationPlan plan)
    {
        CwTransmitVisualizationFrame frame = plan.GetFrame(TimeSpan.Zero);
        TransmitTextCompleted = string.Empty;
        TransmitTextCurrent = string.Empty;
        TransmitTextPending = plan.Text;
        TransmitMorseCompleted = string.Empty;
        TransmitMorseCurrent = string.Empty;
        TransmitMorsePending = frame.MorseCurrent + frame.MorsePending;
        TransmitProgressPercent = 0;
        TransmitProgressTime =
            $"0.0 / {plan.TotalDuration.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture)} s";
    }

    private int ParseTransmitWpmForVisualization() =>
        int.TryParse(
            TransmitWpmText,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int wordsPerMinute) &&
        wordsPerMinute is >= MorseKeyingEncoder.MinimumWordsPerMinute and
            <= MorseKeyingEncoder.MaximumWordsPerMinute
            ? wordsPerMinute
            : 20;

    private async Task RunCqRobotCountdownAsync()
    {
        try
        {
            while ((_cqRobotActive || _aiRobotActive) && !_lifetime.IsCancellationRequested)
            {
                if (_aiRobotActive)
                {
                    ApplyAiRobotTimeline(new AiRobotAgentProgress(
                        _cqRobotStageCode,
                        _aiRemoteCallsign,
                        null,
                        0,
                        CqRobotCurrentAction,
                        DeadlineUtc: _cqRobotDeadlineUtc,
                        CqCallsSent: _cqCallsSent,
                        MaximumCqCalls: _cqMaximumCalls,
                        CqCycleNumber: _cqCycleNumber));
                }
                else
                {
                    UpdateCqRobotDisplay();
                }
                await Task.Delay(TimeSpan.FromMilliseconds(250), _lifetimeToken).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // Closing the GUI stops the robot runner and independent STOP/restore.
        }
    }

    internal void ApplyCqRobotProgress(QsoRobotAgentProgress progress)
    {
        if (_activeQsoRunner?.Session is { } session)
        {
            _qsoAssistant = session;
            _pendingQsoSuggestion = session.PendingSuggestion;
            QsoRemoteCallsign = session.RemoteCallsign ?? "—";
            QsoPhaseText = FormatQsoPhase(session.Phase);
        }
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        if (!string.Equals(_cqRobotStageCode, progress.Stage, StringComparison.Ordinal) ||
            _cqRobotDeadlineUtc != progress.DeadlineUtc)
        {
            _cqRobotStageStartedUtc = nowUtc;
        }
        _cqRobotDeadlineUtc = progress.DeadlineUtc;
        _cqRobotStageCode = progress.Stage;
        _cqRobotProgressDetail = progress.Detail;
        if (!string.IsNullOrWhiteSpace(progress.RemoteCallsign))
        {
            _cqRobotProgressRemoteCallsign = progress.RemoteCallsign;
        }
        _cqCallsSent = progress.CqCallsSent;
        _cqMaximumCalls = progress.MaximumCqCalls;
        _cqCycleNumber = progress.CqCycleNumber;
        _cqRobotStage = progress.Stage switch
        {
            "quiet_guard" => UiText.Get("ListeningBeforeTheFirstCQ"),
            "patrol_listening" => UiText.Format(
                "ListeningBeforeCqSeries",
                progress.CqCycleNumber),
            "activity_patrol_listening" => UiText.Format(
                "CqSeriesPostponed",
                progress.CqCycleNumber),
            "transmitting_cq" => UiText.Format(
                "TransmittingCqInSeries",
                progress.CqCallsSent + 1,
                progress.MaximumCqCalls,
                progress.CqCycleNumber),
            "awaiting_reply" => UiText.Format(
                "CqSentWaitingReply",
                progress.CqCallsSent,
                progress.MaximumCqCalls,
                progress.CqCycleNumber),
            "correspondent_detected" => UiText.Get("AddressedReplyDetectedContinuingTheQSO"),
            "transmitting_answer" => UiText.Get("TransmittingACQReply"),
            "transmitting_exchange" => UiText.Get("TransmittingRSTAndOperatorDetails"),
            "awaiting_exchange" => UiText.Get("WaitingForCorrespondentExchange"),
            "awaiting_closing" => UiText.Get("WaitingForCorrespondentClosing"),
            "phase_retry_transmitting" => UiText.Get("RepeatingCurrentQsoPhase"),
            "phase_retry_waiting" => UiText.Get("WaitingAfterQsoPhaseRetry"),
            "cooldown" => UiText.Get("RobotCooldown"),
            "soft_stop_requested" => UiText.Get("StopAfterCurrentQsoRequested"),
            "soft_stop_completed" => UiText.Get("StopAfterCurrentQsoCompleted"),
            "transmitting_closing" => UiText.Get("TransmittingTheQSOClosing"),
            "worked_before_skipped" => UiText.Format(
                "RobotWorkedBeforeSkipped",
                progress.RemoteCallsign ?? UiText.Get("AutomaticCorrespondent"),
                SelectedBand?.Name ?? "—"),
            _ => progress.Stage
        };
        bool isTransmitting =
            progress.Stage.StartsWith("transmitting", StringComparison.Ordinal) ||
            progress.Stage == "phase_retry_transmitting";
        if (progress.Stage == "cooldown" &&
            string.Equals(progress.Detail, "qso_completed", StringComparison.Ordinal))
        {
            TransmitText = string.Empty;
            ShowQsoCompletion(
                _cqRobotProgressRemoteCallsign,
                UiText.Get("QsoCompletionLoggedRobotListening"));
        }
        else if (progress.Stage is "correspondent_detected" or
                 "transmitting_answer" or "transmitting_exchange")
        {
            if (IsQsoCompletionVisible) _qsoTrafficHistory.Clear();
            HideQsoCompletion();
        }

        CqRobotActivity = isTransmitting ? UiText.Get("TXTRANSMITTING") : UiText.Get("RXRECEIVE");
        CqRobotCurrentAction = _cqRobotStage;
        CqRobotTransmitText = isTransmitting
            ? progress.TransmitText ?? UiText.Get("PreparedCWText")
            : "—";
        if (isTransmitting && !string.IsNullOrWhiteSpace(progress.TransmitText))
        {
            _pendingRobotTransmitText = progress.TransmitText;
            TransmitText = progress.TransmitText;
            PrepareTransmitVisualization(
                progress.TransmitText,
                ParseTransmitWpmForVisualization(),
                EffectiveUseHumanizedCwTiming,
                progress.TimingSeed);
        }

        if (progress.Stage == "worked_before_skipped")
        {
            AddTimeline(_cqRobotStage);
            QsoExplanation = _cqRobotStage;
            CqRobotNextAction = UiText.Get("AfterChecksContinuouslyListenForAnotherStationSCQ");
        }

        UpdateCqRobotDisplay();
        RefreshQsoTimeline();
    }

    private void UpdateCqRobotDisplay()
    {
        if (!_cqRobotActive)
        {
            QsoRobotState = _cqRobotStage;
            if (SelectedRunMode == AgentRunMode.QsoRobot)
            {
                ApplyQsoRobotTimeline();
            }
            return;
        }

        double? remainingSeconds = _cqRobotDeadlineUtc is DateTimeOffset deadline
            ? Math.Max(0, Math.Ceiling((deadline - DateTimeOffset.UtcNow).TotalSeconds))
            : null;
        string countdown = remainingSeconds is double seconds
            ? UiText.Format("RobotRemainingSeconds", seconds)
            : string.Empty;
        QsoRobotState = UiText.Format(
            "QsoRobotActiveState",
            _cqRobotStage,
            countdown);
        CqRobotNextAction = _cqRobotStageCode switch
        {
            "quiet_guard" or "patrol_listening" or "activity_patrol_listening" =>
                remainingSeconds is double quiet
                    ? UiText.Format(
                        "NextCqCountdown",
                        _cqCallsSent + 1,
                        _cqMaximumCalls,
                        quiet)
                    : UiText.Format(
                        "NextCqWithoutCountdown",
                        _cqCallsSent + 1,
                        _cqMaximumCalls),
            "awaiting_reply" when _cqCallsSent < _cqMaximumCalls =>
                remainingSeconds is double reply
                    ? UiText.Format(
                        "ReplyOrNextCqCountdown",
                        _cqCallsSent + 1,
                        _cqMaximumCalls,
                        reply)
                    : UiText.Format(
                        "ReplyOrNextCqWithoutCountdown",
                        _cqCallsSent + 1,
                        _cqMaximumCalls),
            "awaiting_reply" =>
                UiText.Format(
                    "ReplyOrListenBeforeSeries",
                    _cqCycleNumber + 1),
            "transmitting_cq" => UiText.Get("AfterTXReturnToRXAndWaitForAnAddressedReply"),
            "transmitting_exchange" => UiText.Get("AfterTXReturnToRXAndReceiveTheCorrespondentSRST"),
            "awaiting_exchange" =>
                UiText.Get("WaitForExchangeOrRepeatCurrentPhase"),
            "awaiting_closing" =>
                UiText.Get("WaitForClosingOrRepeatCurrentPhase"),
            "phase_retry_transmitting" =>
                UiText.Get("AfterRetryReturnToRXAndContinueTheSamePhase"),
            "phase_retry_waiting" =>
                UiText.Get("WaitForValidAddressedResponseBeforeRetryLimit"),
            "cooldown" =>
                UiText.Get("AfterCooldownReturnToSafeListening"),
            "soft_stop_requested" =>
                UiText.Get("RobotWillStopAfterCurrentQso"),
            "transmitting_closing" => UiText.Get("AfterTXLogTheQSOAndRunSTOPRestore"),
            "correspondent_detected" => UiText.Get("NextStepTransmitRSTAndOperatorDetails"),
            "qso_completed_listening" => _cqRobotInitiateCq
                ? UiText.Get("QSOLoggedListeningBeforeTheNextCQSeries")
                : UiText.Get("QSOLoggedWaitingForTheNextCQFromAnotherStation"),
            _ => CqRobotNextAction
        };
        ApplyQsoRobotTimeline();
    }

    private void UpdateAutomationTimelineForMode()
    {
        if (SelectedRunMode == AgentRunMode.QsoRobot)
        {
            _cqRobotInitiateCq = SelectedQsoRobotStrategy.InitiateCq;
            ApplyQsoRobotTimeline();
            return;
        }

        if (SelectedRunMode == AgentRunMode.AiRobot)
        {
            ApplyAutomationTimeline(new AutomationTimelineSnapshot(
                CqRobotActivity,
                CqRobotCurrentAction,
                UiText.Get("WaitingToStart"),
                0,
                UiText.Get("StartAISession"),
                CqRobotNextAction,
                UiText.Get("OnCommand"),
                UiText.Get("ListenAndReply"),
                UiText.Get("NextStepsDependOnReceivedCWAndTheAIReply"),
                UiText.Get("AfterStart")));
        }
    }

    private void ApplyQsoRobotTimeline()
    {
        if (!HasControl && _observedOperatorActivity?.Presentation is not null) return;
        ApplyAutomationTimeline(QsoRobotTimelinePresenter.Create(
            _cqRobotStageCode,
            _cqCallsSent,
            _cqMaximumCalls,
            _cqCycleNumber,
            _cqRobotInitiateCq,
            _cqRobotReplyWaitSeconds,
            _cqRobotCycleListenSeconds,
            _cqRobotDeadlineUtc,
            _cqRobotStageStartedUtc,
            DateTimeOffset.UtcNow,
            _cqRobotProgressDetail,
            _cqRobotProgressRemoteCallsign));
    }

    private void ApplyAutomationTimeline(AutomationTimelineSnapshot snapshot)
    {
        AutomationCurrentTitle = snapshot.CurrentTitle;
        AutomationCurrentDetail = snapshot.CurrentDetail;
        AutomationCurrentTiming = snapshot.CurrentTiming;
        AutomationCurrentProgressPercent = snapshot.CurrentProgressPercent;
        AutomationNextTitle = snapshot.NextTitle;
        AutomationNextDetail = snapshot.NextDetail;
        AutomationNextTiming = snapshot.NextTiming;
        AutomationFollowingTitle = snapshot.FollowingTitle;
        AutomationFollowingDetail = snapshot.FollowingDetail;
        AutomationFollowingTiming = snapshot.FollowingTiming;
    }

    private static void EnsureRadioConnected(AgentStatusResponse status)
    {
        if (status.Radio.ConnectionState != AgentDeviceConnectionState.Connected)
        {
            throw new InvalidOperationException(
                status.Radio.LastError is { Length: > 0 } issue ? UiText.DescribeDeviceError(issue, "AlertCat") : UiText.Get("RadioIsNotConnected"));
        }
    }

    private void AddTimeline(string value)
    {
        Timeline.Insert(0, UiLocalizer.Translate(value));
        while (Timeline.Count > MaximumTimelineItems)
        {
            Timeline.RemoveAt(Timeline.Count - 1);
        }

        // Diagnostics retain the original technical wording. Only the operator-facing
        // timeline is localized; protocol consumers use stable event codes.
        _diagnosticLog?.Invoke(value);
    }

    private OperatorTrafficItem AddTrafficMessage(
        DateTimeOffset timestamp,
        OperatorTrafficDirection direction,
        string text,
        string? details = null,
        double? wordsPerMinute = null,
        long? frequencyHz = null,
        bool isWorkedBefore = false,
        string? workedBeforeReason = null)
    {
        OperatorTrafficItem item = new(
            timestamp,
            direction,
            text,
            details,
            wordsPerMinute,
            frequencyHz,
            isWorkedBefore,
            workedBeforeReason);
        _qsoTrafficHistory.Add(item);
        if (_qsoTrafficHistory.Count > MaximumTimelineItems) _qsoTrafficHistory.RemoveAt(0);
        TrafficMessages.Insert(0, item);
        while (TrafficMessages.Count > MaximumTimelineItems)
        {
            TrafficMessages.RemoveAt(TrafficMessages.Count - 1);
        }
        return item;
    }

    private void ApplyLogbookSnapshot(
        AgentLogbookResponse logbook,
        HashSet<string>? keysBeforeRequest = null)
    {
        HashSet<string> snapshotKeys = new(StringComparer.Ordinal);
        foreach (AgentLogbookEntry entry in logbook.Entries)
        {
            string key = BuildLogbookKey(entry);
            snapshotKeys.Add(key);
            if (_knownLogbookKeys.Add(key))
            {
                _knownLogbookEntries.Add(entry);
            }
        }

        int liveEntriesMissingFromSnapshot = keysBeforeRequest is null
            ? 0
            : _knownLogbookKeys.Count(key =>
                !keysBeforeRequest.Contains(key) &&
                !snapshotKeys.Contains(key));
        _qsoLogCount = Math.Max(
            _qsoLogCount,
            logbook.TotalCount + liveEntriesMissingFromSnapshot);
        _knownLogbookEntries.Sort(
            static (left, right) => right.StartedAtUtc.CompareTo(left.StartedAtUtc));
        QsoLogSummary = UiText.Format("QsoLogCount", _qsoLogCount);
    }

    private void RegisterLoggedQso(AgentLogbookEntry entry)
    {
        if (entry.Callsign == QsoRemoteCallsign || entry.Callsign == _qsoAssistant?.RemoteCallsign)
        {
            _qsoLogged = true;
            _qsoInterrupted = false;
            ShowQsoCompletion(entry.Callsign, UiText.Get("QsoCompletionLoggedDetail"));
        }
        string key = BuildLogbookKey(entry);
        if (_knownLogbookKeys.Add(key))
        {
            _knownLogbookEntries.Insert(0, entry);
            _qsoLogCount++;
        }

        QsoLogSummary = UiText.Format("QsoLogCount", _qsoLogCount);
    }

    private WorkedBeforeMatch? TryEvaluateWorkedBefore(
        string text,
        long? frequencyHz)
    {
        if (frequencyHz is not long frequency || _operatorProfile is null)
        {
            return null;
        }

        if (!TryExtractRemoteCallsign(text, out string? callsign))
        {
            return null;
        }

        try
        {
            WorkedBeforePolicy policy = new(
                _knownLogbookEntries,
                TimeProvider.System,
                TimeSpan.FromHours(_operatingPreferences.WorkedBeforeWindowHours));
            return policy.Evaluate(callsign!, frequency);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private bool TryExtractRemoteCallsign(string text, out string? callsign)
    {
        callsign = null;
        return _operatorProfile is not null &&
            (CqMessageParser.TryGetCallingStation(text, out callsign) ||
             CqMessageParser.TryGetRemoteStation(
                 text,
                 _operatorProfile.Callsign,
                 out callsign));
    }

    private async Task RefreshWorkedBeforeBadgeAsync(
        OperatorTrafficItem original,
        string callsign,
        long frequencyHz)
    {
        WorkedBeforeResponse response;
        try
        {
            response = await _agent.CheckWorkedBeforeAsync(
                    new CheckWorkedBeforeRequest(
                        callsign,
                        frequencyHz,
                        _operatingPreferences.WorkedBeforeWindowHours),
                    cancellationToken: _lifetimeToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is NotSupportedException or HttpRequestException or
                InvalidDataException or ArgumentException)
        {
            _diagnosticLog?.Invoke(
                $"Authoritative worked-before check was unavailable: {exception.Message}");
            return;
        }

        bool isWorked = response.Decision is
            WorkedBeforeDecision.WorkedThisBandWithinWindow or
            WorkedBeforeDecision.ReservedByAnotherSession;
        string? reason = response.Decision switch
        {
            WorkedBeforeDecision.WorkedThisBandWithinWindow
                when response.LastWorkedAtUtc is DateTimeOffset workedAt =>
                UiText.Format(
                    "WorkedBeforeReasonAt",
                    response.NormalizedCallsign,
                    response.BandName,
                    workedAt.ToLocalTime()),
            WorkedBeforeDecision.WorkedThisBandWithinWindow =>
                UiText.Format(
                    "WorkedBeforeReason",
                    response.NormalizedCallsign,
                    response.BandName),
            WorkedBeforeDecision.ReservedByAnotherSession =>
                UiText.Format(
                    "WorkedBeforeReservedReason",
                    response.NormalizedCallsign,
                    response.BandName),
            WorkedBeforeDecision.WorkedOtherBandWithinWindow =>
                UiText.Format(
                    "WorkedBeforeOtherBandReason",
                    response.NormalizedCallsign,
                    response.OtherBandName ?? UiText.Get("UnknownBand"),
                    response.BandName),
            _ => null
        };
        string? label = response.Decision switch
        {
            WorkedBeforeDecision.WorkedThisBandWithinWindow =>
                UiText.Get("WorkedBeforeBadge"),
            WorkedBeforeDecision.ReservedByAnotherSession =>
                UiText.Get("WorkedBeforeReservedBadge"),
            WorkedBeforeDecision.WorkedOtherBandWithinWindow =>
                UiText.Get("WorkedBeforeOtherBandBadge"),
            _ => null
        };
        _uiContext.Post(
            static state =>
            {
                (
                    MainWindowViewModel target,
                    OperatorTrafficItem previous,
                    bool worked,
                    string? text,
                    string? label) =
                    ((MainWindowViewModel, OperatorTrafficItem, bool, string?, string?))state!;
                for (int index = 0; index < target.TrafficMessages.Count; index++)
                {
                    if (!ReferenceEquals(target.TrafficMessages[index], previous))
                    {
                        continue;
                    }

                    target.TrafficMessages[index] = previous with
                    {
                        IsWorkedBefore = worked,
                        WorkedBeforeReason = text,
                        WorkedBeforeLabel = label
                    };
                    break;
                }
            },
            (this, original, isWorked, reason, label));
    }

    private static string BuildLogbookKey(AgentLogbookEntry entry) =>
        $"{entry.StartedAtUtc.ToUniversalTime():O}|" +
        $"{CallsignIdentity.NormalizeBase(entry.Callsign)}|" +
        $"{entry.FrequencyMegahertz?.ToString(CultureInfo.InvariantCulture) ?? "?"}";

    internal void RecordRobotTransmission(QsoRobotAgentAuditEvent auditEvent)
    {
        string? text = _pendingRobotTransmitText;
        _pendingRobotTransmitText = null;
        if (!auditEvent.AgentAccepted)
        {
            StopTransmitVisualization(
                auditEvent.RadioStateRestored
                    ? UiText.Get("TXSTOPPEDCATConfirmedReturnToRX")
                    : UiText.Get("TXINTERRUPTEDRadioRestorationNotConfirmed"));
            return;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            StopTransmitVisualization(UiText.Get("TXREJECTEDTransmissionNotConfirmed"));
            return;
        }

        CompleteTransmitVisualization(
            auditEvent.RadioStateRestored
                ? UiText.Get("TXCOMPLETECATConfirmedReturnToRX")
                : UiText.Get("CWSENTReturnToRXNotConfirmed"));
        AddTrafficMessage(
            DateTimeOffset.UtcNow,
            OperatorTrafficDirection.Transmitted,
            text,
            auditEvent.RadioStateRestored
                ? UiText.Get("QsoRobotTxRxConfirmed")
                : UiText.Get("QsoRobotRestoreNotConfirmed"),
            frequencyHz: auditEvent.FrequencyHz ?? _confirmedRadioFrequencyHz);
    }

    private static void Trim(ObservableCollection<string> values)
    {
        while (values.Count > MaximumTimelineItems)
        {
            values.RemoveAt(0);
        }
    }

    private static string FormatFrequency(long? frequencyHz) => frequencyHz is null
        ? "—"
        : $"{frequencyHz.Value / 1_000_000d:F6} MHz";

    private bool SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    private bool SetDisplayField(
        ref string field,
        string value,
        [CallerMemberName] string? propertyName = null) =>
        SetField(ref field, UiLocalizer.Translate(value), propertyName);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void RaiseCommandStates()
    {
        NotifyReceiveAccess();
        OnPropertyChanged(nameof(CanPrepareReceivedQso));
        if (RecoverStationSessionCommand is not null) NotifyStationSessionAvailability();
        ((AsyncRelayCommand)EmergencyStopCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)RefreshCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)TakeControlCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)ReleaseControlCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)StartListeningCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)StopListeningCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)SendCwCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)GiveCqCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)StartCqRobotCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)StartAiRobotCommand).RaiseCanExecuteChanged();
    }

    private bool CanEditCw() =>
        !_readOnlyObserver && !IsBusy && IsAgentOnline && HasControl && _hasConfiguredOperator &&
        (!SupportsStationSession || _stationSessionAvailable && !ServerAutomationActive);

    private bool CanSendCw() => CanEditCw() && _textCwTransmitCapabilityEnabled &&
        !_ownsActiveTransmission && !IsStationTransmitting && !_radioSafetyFault;

    private bool CanGiveCq() =>
        CanEditCw() && SelectedRunMode == AgentRunMode.SemiAutomatic && !IsStationTransmitting;

    private bool CanStartCqRobot() =>
        !_readOnlyObserver && !IsBusy && IsAgentOnline && HasControl && _qsoRobotCapabilityEnabled &&
        _robotCredentialAllowed && !_radioSafetyFault &&
        (!SupportsStationSession || _stationSessionAvailable && !ServerAutomationActive) &&
        SelectedRunMode == AgentRunMode.QsoRobot;

    private bool CanStartAiRobot() =>
        !_readOnlyObserver && !IsBusy && IsAgentOnline && HasControl && !_aiRobotActive &&
        (!SupportsStationSession || _stationSessionAvailable && !ServerAutomationActive) &&
        SelectedRunMode == AgentRunMode.AiRobot && !_radioSafetyFault;

    private bool CanTakeControl() =>
        !_readOnlyObserver && !IsBusy && IsAgentOnline && !HasControl && _operatorCredentialAllowed &&
        _handoffClaimToken is null;

    private bool CanReleaseControl() => !IsBusy && HasControl;

    internal void ApplyAiRobotProgress(AiRobotAgentProgress progress)
    {
        _cqRobotStageCode = progress.Phase;
        OnPropertyChanged(nameof(IsAiRobotSessionReady));
        _cqCallsSent = progress.CqCallsSent;
        _cqMaximumCalls = progress.MaximumCqCalls > 0
            ? progress.MaximumCqCalls
            : _cqMaximumCalls;
        _cqCycleNumber = progress.CqCycleNumber;
        _cqRobotDeadlineUtc = progress.DeadlineUtc;
        _cqRobotStageStartedUtc = DateTimeOffset.UtcNow;
        _aiRemoteCallsign = progress.RemoteCallsign;
        QsoRemoteCallsign =
            progress.RemoteCallsign ?? UiText.Get("AutomaticSelection");
        CqRobotCurrentAction = UiText.Get("RobotReviewing");
        CqRobotTransmitText = progress.TransmitText ?? "—";
        switch (progress.Phase)
        {
            case "listening":
                CqRobotActivity = "AI · RX";
                CqRobotNextAction = progress.RemoteCallsign is null
                    ? UiText.Get("WaitForACQOrAnAddressedCall")
                    : UiText.Format(
                        "WaitNextFragmentFrom",
                        progress.RemoteCallsign);
                QsoPhaseText = UiText.Get("AiRobotListening");
                break;
            case "quiet_guard":
                CqRobotActivity = "AI · RX";
                CqRobotNextAction = UiText.Get("TransmitTheFirstCQIfTheFrequencyRemainsQuiet");
                QsoPhaseText = UiText.Get("WaitingBeforeCq");
                break;
            case "patrol_listening":
                CqRobotActivity = "AI · RX";
                CqRobotNextAction = UiText.Get("StartTheNextCQSeriesAfterTheInterval");
                QsoPhaseText = UiText.Get("WaitingNextSeries");
                break;
            case "awaiting_cq_reply":
                CqRobotActivity = "AI · RX";
                CqRobotNextAction = progress.CqCallsSent < progress.MaximumCqCalls
                    ? UiText.Get("SelectTheCorrespondentOnAReplyOtherwiseTransmitTheNextCQ")
                    : UiText.Get("SelectTheCorrespondentOnAReplyOtherwiseReturnToLongReceive");
                QsoPhaseText = UiText.Get("AwaitingCqReply");
                break;
            case "correspondent_selected":
                HideQsoCompletion();
                CqRobotActivity = UiText.Get("AICORRESPONDENT");
                CqRobotNextAction = UiText.Get("CheckAddressingAndPrepareTheFirstReply");
                QsoPhaseText = UiText.Get("CorrespondentSelected");
                break;
            case "ai_request":
                CqRobotActivity = UiText.Get("AIPREPARINGREPLY");
                CqRobotNextAction = UiText.Get("CheckTheReplyAgainstLocalCWPolicyThenPermitTX");
                QsoPhaseText = UiText.Get("RequestingAi");
                break;
            case "ai_reply_rejected":
                CqRobotActivity = UiText.Get("AiReplyNotSent");
                CqRobotCurrentAction = UiText.Get("AiReplyRejectedByLocalPolicy");
                CqRobotNextAction = UiText.Get("WaitForTheNextFragment");
                QsoPhaseText = UiText.Get("AiPreviewRejected");
                QsoExplanation = DescribeAiPolicyDecision(progress.Detail);
                StatusMessage = QsoExplanation;
                AddTimeline(QsoExplanation);
                break;
            case "transmitting":
            case "transmitting_cq":
                CqRobotActivity = "AI · TX";
                CqRobotNextAction = progress.Phase == "transmitting_cq"
                    ? UiText.Get("WaitForConfirmedRXAndListenForACQReply")
                    : UiText.Get("WaitForConfirmedRXAndReopenAudioReceive");
                QsoPhaseText = progress.Phase == "transmitting_cq"
                    ? UiText.Get("AiRobotTransmittingCq")
                    : UiText.Get("AiRobotTransmitting");
                if (!string.IsNullOrWhiteSpace(progress.TransmitText))
                {
                    _pendingAiTransmitText = progress.TransmitText;
                    TransmitText = progress.TransmitText;
                    PrepareTransmitVisualization(
                        progress.TransmitText,
                        ParseTransmitWpmForVisualization(),
                        EffectiveUseHumanizedCwTiming,
                        progress.TimingSeed);
                }
                break;
            case "worked_before_skipped":
                CqRobotActivity = "AI · RX";
                CqRobotNextAction = UiText.Get("WaitForACQOrAnAddressedCall");
                QsoPhaseText = UiText.Get("AwaitingCq");
                QsoExplanation = UiText.Format(
                    "RobotWorkedBeforeSkipped",
                    progress.RemoteCallsign ?? UiText.Get("AutomaticCorrespondent"),
                    SelectedBand?.Name ?? "—");
                AddTimeline(QsoExplanation);
                break;
            case "closing_guard":
            case "cooldown":
                CqRobotActivity = "AI · RX";
                if (string.Equals(
                        progress.Detail,
                        "formal_qso_completed",
                        StringComparison.Ordinal))
                {
                    TransmitText = string.Empty;
                    ShowQsoCompletion(
                        progress.RemoteCallsign,
                        UiText.Get("QsoCompletionLoggedRobotListening"));
                    CqRobotCurrentAction = UiText.Get("QSOCompletedAndLoggedToADIF");
                    CqRobotNextAction = UiText.Get("AfterCooldownReturnToSafeListening");
                    QsoPhaseText = UiText.Get("QSOCompleted");
                    QsoExplanation = UiText.Get("Repeated73WillReceiveOneClosingReply");
                }
                else
                {
                    CqRobotCurrentAction = UiText.Get("RobotCooldown");
                    CqRobotNextAction = UiText.Get("AfterCooldownReturnToSafeListening");
                    QsoPhaseText = UiText.Get("RobotCooldown");
                }
                break;
            case "soft_stop_requested":
                CqRobotActivity = "AI · RX";
                CqRobotCurrentAction = UiText.Get("StopAfterCurrentQsoRequested");
                CqRobotNextAction = UiText.Get("RobotWillStopAfterCurrentQso");
                QsoPhaseText = UiText.Get("StopAfterCurrentQsoRequested");
                break;
        }

        if (CqRobotCurrentAction == UiText.Get("RobotReviewing")) CqRobotCurrentAction = QsoPhaseText;
        ApplyAiRobotTimeline(progress);
    }

    private static string DescribeRobotOutcome(string code, bool completed) => UiText.Get(code switch
    {
        "mode_handoff" => "QsoModeSwitchComplete",
        "session_timeout" => "RobotTimeout",
        "transmission_limit_reached" => "RobotTxLimit",
        "attempt_limit" => "RobotAttemptLimit",
        "ai_request_limit_reached" => "AiRequestLimitReached",
        _ => completed ? "RobotFinished" : "RobotInterrupted"
    });

    private static string DescribeAiPolicyDecision(string code) => UiText.Get(code switch
    {
        "empty_reply" => "AiPolicyEmptyReply",
        "body_too_long" => "AiPolicyBodyTooLong",
        "unsupported_character" => "AiPolicyUnsupportedCharacter",
        "callsign_in_body" => "AiPolicyUnexpectedCallsign",
        "message_too_long" => "AiPolicyMessageTooLong",
        "message_not_cw_safe" => "AiPolicyMessageNotCwSafe",
        "duration_too_long" => "AiPolicyDurationTooLong",
        "not_addressed_to_session" => "AiPolicyNotAddressed",
        _ => "AiPolicyGenericRejection"
    });

    internal void RecordAiRobotTransmission(AiRobotAgentAuditEvent auditEvent)
    {
        string? text = _pendingAiTransmitText;
        _pendingAiTransmitText = null;
        if (!auditEvent.AgentAccepted || string.IsNullOrWhiteSpace(text))
        {
            if (!auditEvent.RadioStateRestored)
            {
                StopTransmitVisualization(UiText.Get("AiTxInterruptedRestoreNotConfirmed"));
            }
            return;
        }

        CompleteTransmitVisualization(
            auditEvent.RadioStateRestored
                ? UiText.Get("AiTxCompleteRxConfirmed")
                : UiText.Get("AiCwSentRxNotConfirmed"));
        if (auditEvent.RadioStateRestored && _qsoAssistant is not null)
        {
            if (_qsoAssistant.PendingSuggestion is { } pending && _qsoAssistant.MatchesPendingPurpose(text))
                _qsoAssistant.ConfirmSent(pending, text);
            else if (_qsoAssistant.PendingSuggestion is null)
                _qsoAssistant.TryRegisterTransmittedCq(text);
            _pendingQsoSuggestion = _qsoAssistant.PendingSuggestion;
        }
        AddTrafficMessage(
            DateTimeOffset.UtcNow,
            OperatorTrafficDirection.Transmitted,
            text,
            auditEvent.RadioStateRestored
                ? UiText.Get("AiRobotTxRxConfirmed")
                : UiText.Get("AiRobotRestoreNotConfirmed"),
            frequencyHz: auditEvent.FrequencyHz ?? _confirmedRadioFrequencyHz);
    }

    private void ApplyAiRobotTimeline(AiRobotAgentProgress progress)
    {
        string phase = progress.Phase;
        if (phase is "quiet_guard" or "patrol_listening" or "awaiting_cq_reply")
        {
            ApplyAutomationTimeline(QsoRobotTimelinePresenter.Create(
                phase == "awaiting_cq_reply" ? "awaiting_reply" : phase,
                progress.CqCallsSent,
                progress.MaximumCqCalls,
                progress.CqCycleNumber,
                true,
                _cqRobotReplyWaitSeconds,
                _cqRobotCycleListenSeconds,
                progress.DeadlineUtc,
                _cqRobotStageStartedUtc,
                DateTimeOffset.UtcNow));
            return;
        }

        AutomationTimelineSnapshot snapshot = phase switch
        {
            "listening" => new(
                UiText.Get("Listening"),
                CqRobotCurrentAction,
                UiText.Get("NoTimer"),
                0,
                UiText.Get("RecognizeACallOrFragment"),
                UiText.Get("TheScenarioContinuesImmediatelyAfterAConfidentDecode"),
                UiText.Get("OnEvent"),
                UiText.Get("PrepareAIReply"),
                UiText.Get("AfterCheckingAddressingAndQSOContext"),
                UiText.Get("Then")),
            "correspondent_selected" => new(
                UiText.Get("CorrespondentSelected"),
                CqRobotCurrentAction,
                UiText.Get("Now"),
                0,
                UiText.Get("PrepareAIReply"),
                UiText.Get("TheRequestWillUseTheConfiguredAIProvider"),
                UiText.Get("NextEvent"),
                UiText.Get("CheckCWPolicy"),
                UiText.Get("OnlyAnApprovedReplyCanProceedToAutomaticTX"),
                UiText.Get("Then")),
            "ai_request" => new(
                UiText.Get("AIIsPreparingAReply"),
                CqRobotCurrentAction,
                UiText.Get("WaitingForAPI"),
                0,
                UiText.Get("ReviewThePreparedText"),
                UiText.Get("LocalPolicyWillCheckLengthAddressingAndTXLimits"),
                UiText.Get("AfterTheAPIReply"),
                UiText.Get("TransmitApprovedCW"),
                UiText.Get("AgentWillTransmitAndConfirmTheReturnToRX"),
                UiText.Get("Then")),
            "transmitting" or "transmitting_cq" => new(
                phase == "transmitting_cq" ? UiText.Get("TransmittingCQ") : UiText.Get("TransmittingAIReply"),
                CqRobotCurrentAction,
                UiText.Get("Now"),
                0,
                UiText.Get("ReturnToRX"),
                UiText.Get("AgentWillConfirmTheEndOfTransmissionAndReopenAudioReceive"),
                UiText.Get("ImmediatelyAfterTX"),
                UiText.Get("WaitForTheNextFragment"),
                UiText.Get("TheConversationContinuesWithTheCurrentSessionContext"),
                UiText.Get("Then")),
            _ => new(
                CqRobotActivity,
                CqRobotCurrentAction,
                UiText.Get("OnEvent"),
                0,
                UiText.Get("ContinueAIScenario"),
                CqRobotNextAction,
                UiText.Get("NextEvent"),
                UiText.Get("ReturnToListening"),
                UiText.Get("AfterTheCurrentStepCompletes"),
                UiText.Get("Then"))
        };
        ApplyAutomationTimeline(snapshot);
    }

    private sealed class DesktopAiRobotSink(
        MainWindowViewModel viewModel,
        IAiRobotAgentAuditSink auditSink) :
        IAiRobotAgentAuditSink,
        IAiRobotAgentProgressSink
    {
        public async ValueTask AppendEventAsync(
            AiRobotAgentAuditEvent auditEvent,
            CancellationToken cancellationToken = default)
        {
            await auditSink.AppendEventAsync(auditEvent, cancellationToken).ConfigureAwait(false);
            viewModel._uiContext.Post(
                static state =>
                {
                    (MainWindowViewModel target, AiRobotAgentAuditEvent item) =
                        ((MainWindowViewModel, AiRobotAgentAuditEvent))state!;
                    target.RecordAiRobotTransmission(item);
                    target.AddTimeline(UiText.Format("AiStepSummary", item.Sequence, item.ProviderId,
                        UiText.Get(item.AgentAccepted ? "TxAccepted" : "TxNotAccepted"),
                        UiText.Get(item.RadioStateRestored ? "RestoreConfirmed" : "RestoreUnconfirmed")));
                },
                (viewModel, auditEvent));
        }

        public ValueTask ReportAsync(
            AiRobotAgentProgress progress,
            CancellationToken cancellationToken = default)
        {
            viewModel._uiContext.Post(
                static state =>
                {
                    (MainWindowViewModel target, AiRobotAgentProgress item) =
                        ((MainWindowViewModel, AiRobotAgentProgress))state!;
                    target.ApplyAiRobotProgress(item);
                },
                (viewModel, progress));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class DesktopQsoRobotSink(
        MainWindowViewModel viewModel,
        IQsoRobotAgentAuditSink auditSink) :
        IQsoRobotAgentAuditSink,
        IQsoRobotAgentProgressSink
    {
        public async ValueTask AppendEventAsync(
            QsoRobotAgentAuditEvent auditEvent,
            CancellationToken cancellationToken = default)
        {
            await auditSink.AppendEventAsync(auditEvent, cancellationToken).ConfigureAwait(false);
            viewModel._uiContext.Post(
                static state =>
                {
                    (MainWindowViewModel target, QsoRobotAgentAuditEvent item) =
                        ((MainWindowViewModel, QsoRobotAgentAuditEvent))state!;
                    target.RecordRobotTransmission(item);
                    target.AddTimeline(UiText.Format("RobotStepSummary", item.Sequence, item.CharacterCount,
                        UiText.Get(item.AgentAccepted ? "TxAccepted" : "TxNotAccepted"),
                        UiText.Get(item.RadioStateRestored ? "RestoreConfirmed" : "RestoreUnconfirmed")));
                },
                (viewModel, auditEvent));
        }

        public ValueTask ReportAsync(
            QsoRobotAgentProgress progress,
            CancellationToken cancellationToken = default)
        {
            viewModel._uiContext.Post(
                static state =>
                {
                    (MainWindowViewModel target, QsoRobotAgentProgress item) =
                        ((MainWindowViewModel, QsoRobotAgentProgress))state!;
                    target.ApplyCqRobotProgress(item);
                },
                (viewModel, progress));
            return ValueTask.CompletedTask;
        }
    }

    public void Dispose()
    {
        lock (_lifecycleSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        BeginClose();
        _transmitAnimationVersion++;
        _operatingPreferencesSaveDelay?.Cancel();
        _operatingPreferencesSaveDelay?.Dispose();
        ResetAiPreviewSession();
        // Do not dispose the source while async continuations may still register
        // the cached token. It becomes collectible together with this ViewModel.
    }
}
