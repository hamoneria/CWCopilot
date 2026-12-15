using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using CWCopilot.Agent.Client;
using CWCopilot.AI;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop.ViewModels;

public sealed partial class SettingsWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IAgentApiClient _agent;
    private readonly AiProviderSettingsStore _aiSettingsStore;
    private readonly IAiCredentialStore _aiCredentialStore;
    private readonly AiProviderConnectionTester _aiConnectionTester;
    private readonly DesktopCwStylePreferencesStore? _cwStylePreferencesStore;
    private readonly DesktopOperatingPreferencesStore? _operatingPreferencesStore;
    private readonly Action<string>? _diagnosticLog;
    private readonly string? _existingLeaseToken;
    private readonly CancellationTokenSource _lifetime = new();
    private string _callsign = string.Empty;
    private string _operatorName = string.Empty;
    private string _qth = string.Empty;
    private string _locator = string.Empty;
    private string _country = string.Empty;
    private string _city = string.Empty;
    private string _stationProfileSummary =
        UiText.Get("LoadingTheActiveStation");
    private string _hardwareSummary = UiText.Get("Loading");
    private string _audioSummary = UiText.Get("Loading");
    private string? _selectedHardwarePort;
    private string? _selectedHardwareAudioInputId;
    private string _hardwareBaudRateText = "19200";
    private string? _savedHardwarePort;
    private string? _savedHardwareAudioInputId;
    private string _savedCwOutputId = string.Empty;
    private string _selectedCwOutputId = string.Empty;
    private int _savedCwOutputLevel = 10;
    private int _cwOutputLevel = 10;
    private bool _hasCwAudioOutputSelection;
    private int _savedHardwareBaudRate = 19_200;
    private bool _hasHardwareDiscovery;
    private bool _savedHardwareUnavailable;
    private AgentOperatorProfile? _savedOperator;
    private Dictionary<string, int> _savedTransmitLimits = new(StringComparer.OrdinalIgnoreCase);
    private string _statusMessage =
        UiText.Get("SettingsReviewHint");
    private string _aiProviderId = "offline-deterministic";
    private string _aiModel = string.Empty;
    private string _aiEndpoint = string.Empty;
    private string _pendingAiApiKey = string.Empty;
    private string _aiCredentialStatus = UiText.Get("NoKeyIsRequired");
    private string _aiGigaChatScope = "GIGACHAT_API_PERS";
    private string _aiMaximumHistoryTurnsText = "6";
    private string _workedBeforeWindowHoursText = "24";
    private string _robotExchangeTimeoutSecondsText = "40";
    private string _robotClosingTimeoutSecondsText = "30";
    private string _robotMaximumPhaseRetriesText = "2";
    private string _robotCooldownSecondsText = "15";
    private string _aiDryRunSummary =
        UiText.Get("TheOfflineTestHasNotBeenRunYet");
    private string _aiConnectionSummary =
        UiText.Get("TheSelectedAPIConnectionHasNotBeenTestedYet");
    private bool _aiShareName;
    private bool _aiShareQth;
    private bool _aiShareLocator;
    private bool _aiShareCountry;
    private bool _aiShareCity;
    private bool _aiPreviewEnabled;
    private bool _aiRobotEnabled;
    private string _cwWordsPerMinuteText = "20";
    private bool _useHumanizedCwTiming;
    private bool _isBusy;
    private bool _lastOperationSucceeded;
    private bool _disposed;
    private bool _hasSavedOperator;

    public SettingsWindowViewModel(
        IAgentApiClient agent,
        Action<string>? diagnosticLog = null,
        AiProviderSettingsStore? aiSettingsStore = null,
        IAiCredentialStore? aiCredentialStore = null,
        AiProviderConnectionTester? aiConnectionTester = null,
        DesktopCwStylePreferencesStore? cwStylePreferencesStore = null,
        DesktopOperatingPreferencesStore? operatingPreferencesStore = null,
        string? existingLeaseToken = null,
        bool readOnlyStation = false)
    {
        CanEditStation = !readOnlyStation;
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        _diagnosticLog = diagnosticLog;
        _existingLeaseToken = existingLeaseToken;
        CWCopilotDataPaths dataPaths =
            DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory);
        _aiSettingsStore = aiSettingsStore ?? new AiProviderSettingsStore(
            Path.Combine(dataPaths.UserSettingsDirectory, "ai.json"));
        _aiCredentialStore = aiCredentialStore ?? new WindowsCredentialManagerAiStore(
            DesktopInstanceContext.CredentialPrefix("AI"));
        _aiConnectionTester = aiConnectionTester ?? new AiProviderConnectionTester();
        _cwStylePreferencesStore = cwStylePreferencesStore;
        _operatingPreferencesStore = operatingPreferencesStore;
        foreach (AiProviderDescriptor provider in AiProviderCatalog.Providers)
        {
            AiProviders.Add(provider with
            {
                DisplayName = LocalizeAiProviderName(provider)
            });
        }
        foreach (CwBandRecommendation band in IaruRegion1CwBandCatalog.Bands)
        {
            TransmitBands.Add(new TransmitBandSelectionItem(band.Name));
        }

        SaveCommand = new AsyncRelayCommand(
            SaveAsync,
            () => !IsBusy);
        SaveAiCommand = new AsyncRelayCommand(SaveAiAsync, () => !IsBusy);
        RunAiDryRunCommand = new AsyncRelayCommand(RunAiDryRunAsync, () => !IsBusy);
        TestAiConnectionCommand = new AsyncRelayCommand(TestAiConnectionAsync, () => !IsBusy);
        DeleteAiKeyCommand = new AsyncRelayCommand(DeleteAiKeyAsync, () => !IsBusy);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand SaveCommand { get; }

    public ICommand SaveAiCommand { get; }

    public ICommand RunAiDryRunCommand { get; }

    public ICommand TestAiConnectionCommand { get; }

    public ICommand DeleteAiKeyCommand { get; }

    public bool CanEditStation { get; }

    public ObservableCollection<string> DiagnosticFiles { get; } = [];

    public ObservableCollection<TransmitBandSelectionItem> TransmitBands { get; } = [];

    public ObservableCollection<string> HardwareSerialPorts { get; } = [];

    public ObservableCollection<AgentAudioInputOption> HardwareAudioInputs { get; } = [];
    public ObservableCollection<AgentAudioInputOption> CwAudioOutputs { get; } = [];

    public bool HasCwAudioOutputSelection
    {
        get => _hasCwAudioOutputSelection;
        private set => SetField(ref _hasCwAudioOutputSelection, value);
    }

    public string SelectedCwOutputId
    {
        get => _selectedCwOutputId;
        set { if (SetField(ref _selectedCwOutputId, value ?? string.Empty)) OnPropertyChanged(nameof(HardwareSelectionStatus)); }
    }

    public int CwOutputLevel
    {
        get => _cwOutputLevel;
        set { if (SetField(ref _cwOutputLevel, Math.Clamp(value, 1, 100))) OnPropertyChanged(nameof(HardwareSelectionStatus)); }
    }

    public ObservableCollection<AiProviderDescriptor> AiProviders { get; } = [];

    private static string LocalizeAiProviderName(AiProviderDescriptor provider) =>
        provider.Id switch
        {
            "offline-deterministic" => UiText.Get("CWCopilotOfflineTest"),
            "ollama" => UiText.Get("OllamaLocal"),
            "lmstudio" => UiText.Get("LMStudioLocal"),
            "llamacpp" => UiText.Get("LlamaCppServerLocal"),
            "openai-compatible" => UiText.Get("OtherOpenAICompatibleServer"),
            _ => provider.DisplayName
        };

    public string Callsign
    {
        get => _callsign;
        set => SetField(ref _callsign, value);
    }

    public string OperatorName
    {
        get => _operatorName;
        set => SetField(ref _operatorName, value);
    }

    public string Qth
    {
        get => _qth;
        set => SetField(ref _qth, value);
    }

    public string Locator
    {
        get => _locator;
        set => SetField(ref _locator, value);
    }

    public string Country
    {
        get => _country;
        set => SetField(ref _country, value);
    }

    public string City
    {
        get => _city;
        set => SetField(ref _city, value);
    }

    public string StationProfileSummary
    {
        get => _stationProfileSummary;
        private set => SetDisplayField(ref _stationProfileSummary, value);
    }

    public string HardwareSummary
    {
        get => _hardwareSummary;
        private set => SetDisplayField(ref _hardwareSummary, value);
    }

    public string AudioSummary
    {
        get => _audioSummary;
        private set => SetDisplayField(ref _audioSummary, value);
    }

    public string? SelectedHardwarePort
    {
        get => _selectedHardwarePort;
        set { if (SetField(ref _selectedHardwarePort, value)) OnPropertyChanged(nameof(HardwareSelectionStatus)); }
    }

    public string? SelectedHardwareAudioInputId
    {
        get => _selectedHardwareAudioInputId;
        set { if (SetField(ref _selectedHardwareAudioInputId, value)) OnPropertyChanged(nameof(HardwareSelectionStatus)); }
    }

    public string HardwareBaudRateText
    {
        get => _hardwareBaudRateText;
        set { if (SetField(ref _hardwareBaudRateText, value)) OnPropertyChanged(nameof(HardwareSelectionStatus)); }
    }

    public string HardwareSelectionStatus => !HasHardwareDiscovery ? string.Empty :
        UiText.Get(HardwareProfileChanged() ? "HardwareSelectionPending" :
            _savedHardwareUnavailable ? "HardwareSelectionUnavailable" : "HardwareSelectionSaved");

    public string CwWordsPerMinuteText
    {
        get => _cwWordsPerMinuteText;
        set
        {
            if (SetField(ref _cwWordsPerMinuteText, value))
            {
                OnPropertyChanged(nameof(CwWordsPerMinuteSliderValue));
                OnPropertyChanged(nameof(CwSpeedDescription));
                OnPropertyChanged(nameof(CwRhythmDescription));
            }
        }
    }

    public double CwWordsPerMinuteSliderValue
    {
        get => int.TryParse(
            CwWordsPerMinuteText,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int value) ? value : 20;
        set => CwWordsPerMinuteText =
            ((int)Math.Round(value, MidpointRounding.AwayFromZero))
            .ToString(CultureInfo.InvariantCulture);
    }

    public bool UseHumanizedCwTiming
    {
        get => _useHumanizedCwTiming;
        set
        {
            if (SetField(ref _useHumanizedCwTiming, value))
            {
                OnPropertyChanged(nameof(CwRhythmDescription));
            }
        }
    }

    public string CwSpeedDescription =>
        UiText.DescribeCwSpeed(ParseCwWordsPerMinute());

    public string CwRhythmDescription => UseHumanizedCwTiming
        ? UiText.Format(
            "HumanKeyingDescription",
            UiText.DescribeCwHumanization(ParseCwWordsPerMinute()))
        : UiText.Get("EvenRhythmDescription");

    public bool HasHardwareDiscovery
    {
        get => _hasHardwareDiscovery;
        private set => SetField(ref _hasHardwareDiscovery, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetDisplayField(ref _statusMessage, value);
    }

    public string AiProviderId
    {
        get => _aiProviderId;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (SetField(ref _aiProviderId, value))
            {
                _pendingAiApiKey = string.Empty;
                ApplyProviderDefaults();
                NotifyAiProviderFields();
            }
        }
    }

    public string AiModel
    {
        get => _aiModel;
        set => SetField(ref _aiModel, value);
    }

    public string AiEndpoint
    {
        get => _aiEndpoint;
        set
        {
            if (SetField(ref _aiEndpoint, value))
            {
                OnPropertyChanged(nameof(AiEffectiveEndpointSummary));
            }
        }
    }

    public string AiModelFormatHint => AiProviderId.Equals(
        "yandex",
        StringComparison.OrdinalIgnoreCase)
        ? UiText.Get("YandexModelUriHint")
        : UiText.Get("ProviderModelIdHint");

    public bool IsAiEndpointReadOnly =>
        !AiProviderCatalog.GetRequired(AiProviderId).AllowsCustomEndpoint;

    public string AiEffectiveEndpointSummary => BuildEffectiveEndpointSummary();

    public bool UsesAiHttp => AiProviderCatalog.GetRequired(AiProviderId).Protocol != AiProviderProtocol.Offline;
    public bool ShowAiPermission => UsesAiHttp || _serverAiSettings is not null && !SupportsAiPolicy;
    public bool HasAiCredentialField => AiProviderCatalog.GetRequired(AiProviderId).Authentication != AiProviderAuthentication.None;

    private void NotifyAiProviderFields()
    {
        OnPropertyChanged(nameof(AiModelFormatHint));
        OnPropertyChanged(nameof(IsAiEndpointReadOnly));
        OnPropertyChanged(nameof(AiEffectiveEndpointSummary));
        OnPropertyChanged(nameof(IsGigaChatProvider));
        OnPropertyChanged(nameof(UsesAiHttp));
        OnPropertyChanged(nameof(ShowAiPermission));
        OnPropertyChanged(nameof(HasAiCredentialField));
    }

    public bool IsGigaChatProvider => AiProviderId.Equals(
        "gigachat",
        StringComparison.OrdinalIgnoreCase);

    public string AiCredentialStatus
    {
        get => _aiCredentialStatus;
        private set => SetDisplayField(ref _aiCredentialStatus, value);
    }

    public string AiGigaChatScope
    {
        get => _aiGigaChatScope;
        set => SetField(ref _aiGigaChatScope, value);
    }

    public string AiMaximumHistoryTurnsText
    {
        get => _aiMaximumHistoryTurnsText;
        set => SetField(ref _aiMaximumHistoryTurnsText, value);
    }

    public string WorkedBeforeWindowHoursText
    {
        get => _workedBeforeWindowHoursText;
        set => SetField(ref _workedBeforeWindowHoursText, value);
    }

    public string RobotExchangeTimeoutSecondsText
    {
        get => _robotExchangeTimeoutSecondsText;
        set => SetField(ref _robotExchangeTimeoutSecondsText, value);
    }

    public string RobotClosingTimeoutSecondsText
    {
        get => _robotClosingTimeoutSecondsText;
        set => SetField(ref _robotClosingTimeoutSecondsText, value);
    }

    public string RobotMaximumPhaseRetriesText
    {
        get => _robotMaximumPhaseRetriesText;
        set => SetField(ref _robotMaximumPhaseRetriesText, value);
    }

    public string RobotCooldownSecondsText
    {
        get => _robotCooldownSecondsText;
        set => SetField(ref _robotCooldownSecondsText, value);
    }

    public string AiDryRunSummary
    {
        get => _aiDryRunSummary;
        private set => SetDisplayField(ref _aiDryRunSummary, value);
    }

    public string AiConnectionSummary
    {
        get => _aiConnectionSummary;
        private set => SetDisplayField(ref _aiConnectionSummary, value);
    }

    public bool AiShareName
    {
        get => _aiShareName;
        set => SetField(ref _aiShareName, value);
    }

    public bool AiShareQth
    {
        get => _aiShareQth;
        set => SetField(ref _aiShareQth, value);
    }

    public bool AiShareLocator
    {
        get => _aiShareLocator;
        set => SetField(ref _aiShareLocator, value);
    }

    public bool AiShareCountry
    {
        get => _aiShareCountry;
        set => SetField(ref _aiShareCountry, value);
    }

    public bool AiShareCity
    {
        get => _aiShareCity;
        set => SetField(ref _aiShareCity, value);
    }

    public bool AiPreviewEnabled
    {
        get => _aiPreviewEnabled;
        set => SetField(ref _aiPreviewEnabled, value);
    }

    public bool AiRobotEnabled
    {
        get => _aiRobotEnabled;
        set => SetField(ref _aiRobotEnabled, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                ((AsyncRelayCommand)SaveCommand).RaiseCanExecuteChanged();
                ((AsyncRelayCommand)SaveAiCommand).RaiseCanExecuteChanged();
                ((AsyncRelayCommand)RunAiDryRunCommand).RaiseCanExecuteChanged();
                ((AsyncRelayCommand)TestAiConnectionCommand).RaiseCanExecuteChanged();
                ((AsyncRelayCommand)DeleteAiKeyCommand).RaiseCanExecuteChanged();
            }
        }
    }

    public bool LastOperationSucceeded
    {
        get => _lastOperationSucceeded;
        private set => SetField(ref _lastOperationSucceeded, value);
    }

    public async Task LoadAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await RunAsync(
            UiText.Get("LoadingSettings"),
            async () =>
            {
                if (_cwStylePreferencesStore is not null &&
                    await _cwStylePreferencesStore.LoadAsync(_lifetime.Token)
                        .ConfigureAwait(true) is { } cwStyle)
                {
                    ApplyCwStyle(cwStyle);
                }
                if (_operatingPreferencesStore is not null)
                {
                    DesktopOperatingPreferences operating =
                        await _operatingPreferencesStore.LoadAsync(_lifetime.Token)
                            .ConfigureAwait(true);
                    WorkedBeforeWindowHoursText =
                        operating.WorkedBeforeWindowHours.ToString(
                            CultureInfo.InvariantCulture);
                    RobotExchangeTimeoutSecondsText =
                        operating.RobotExchangeTimeoutSeconds.ToString(
                            CultureInfo.InvariantCulture);
                    RobotClosingTimeoutSecondsText =
                        operating.RobotClosingTimeoutSeconds.ToString(
                            CultureInfo.InvariantCulture);
                    RobotMaximumPhaseRetriesText =
                        operating.RobotMaximumPhaseRetries.ToString(
                            CultureInfo.InvariantCulture);
                    RobotCooldownSecondsText =
                        operating.RobotCooldownSeconds.ToString(
                            CultureInfo.InvariantCulture);
                }
                if (!await LoadServerAiSettingsAsync().ConfigureAwait(true))
                    ApplyAi(await _aiSettingsStore.LoadAsync(_lifetime.Token).ConfigureAwait(true));
                Apply(await _agent.GetSettingsAsync(_lifetime.Token).ConfigureAwait(true));
                try
                {
                    ApplyHardwareDiscovery(await _agent.GetHardwareDiscoveryAsync(_lifetime.Token)
                        .ConfigureAwait(true));
                }
                catch (NotSupportedException)
                {
                    HasHardwareDiscovery = false;
                }
                catch (HttpRequestException exception) when (
                    exception.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    HasHardwareDiscovery = false;
                }
                AgentDiagnosticsResponse diagnostics = await _agent.GetDiagnosticsAsync(
                        limit: 10,
                        _lifetime.Token)
                    .ConfigureAwait(true);
                DiagnosticFiles.Clear();
                foreach (AgentDiagnosticFile file in diagnostics.Files)
                {
                    DiagnosticFiles.Add(
                        $"{file.LastWriteTimeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}  " +
                        $"{file.Name}  ({file.Length / 1024d:F1} KiB)");
                }
            })
            .ConfigureAwait(true);
    }

    public async Task SaveAsync()
    {
        if (!CanEditStation)
        {
            LastOperationSucceeded = true;
            return;
        }
        await RunAsync(
            UiText.Get("SavingProfile"),
            async () =>
            {
                StationSavePlan plan = CreateStationSavePlan();
                AgentOperatorProfile? requestedOperator = plan.Operator;
                bool operatorChanged = plan.OperatorChanged;
                UpdateHardwareProfileRequest? hardwareRequest = plan.Hardware;
                AgentTransmitBandPowerLimit[] requestedLimits = plan.TransmitLimits;
                bool bandsChanged = plan.TransmitLimitsChanged;
                if (!operatorChanged && hardwareRequest is null && !bandsChanged) return;

                string? leaseToken = _existingLeaseToken;
                bool ownsLease = leaseToken is null;
                if (ownsLease)
                {
                    OperatorLeaseResponse lease = await _agent.AcquireLeaseAsync(
                            new AcquireOperatorLeaseRequest("CWCopilot Desktop Settings", 30), _lifetime.Token)
                        .ConfigureAwait(true);
                    leaseToken = lease.LeaseToken;
                }
                try
                {
                    if (hardwareRequest is not null)
                    {
                        AgentHardwareSettings configured = await _agent.UpdateHardwareProfileAsync(
                            leaseToken!, hardwareRequest, _lifetime.Token).ConfigureAwait(true);
                        _savedHardwarePort = hardwareRequest.PortName;
                        _savedHardwareAudioInputId = hardwareRequest.AudioInputId;
                        _savedHardwareBaudRate = hardwareRequest.BaudRate;
                        if (hardwareRequest.CwAudioOutputId is { } savedOutput)
                        {
                            _savedCwOutputId = savedOutput;
                            _savedCwOutputLevel = CwOutputLevel;
                        }
                        _savedHardwareUnavailable = false;
                        OnPropertyChanged(nameof(HardwareSelectionStatus));
                        ApplyHardware(configured, applyTransmitBands: false);
                        RecordSavedSection("SettingsSavedHardware");
                    }
                    if (operatorChanged && requestedOperator is not null)
                    {
                        AgentOperatorProfile saved = await _agent.UpdateOperatorProfileAsync(leaseToken!,
                            new(requestedOperator.Callsign, requestedOperator.Name, requestedOperator.Qth,
                                requestedOperator.Locator, requestedOperator.Country, requestedOperator.City),
                            _lifetime.Token).ConfigureAwait(true);
                        ApplyOperator(saved);
                        _hasSavedOperator = true;
                        RecordSavedSection("SettingsSavedOperator");
                    }
                    if (bandsChanged)
                    {
                        AgentHardwareSettings hardware = await _agent.UpdateTransmitBandsAsync(leaseToken!,
                            new UpdateTransmitBandsRequest(
                                requestedLimits.Select(static limit => limit.BandName).ToArray(), requestedLimits),
                            _lifetime.Token).ConfigureAwait(true);
                        ApplyHardware(hardware);
                        RecordSavedSection("SettingsSavedTxLimits");
                    }
                    _diagnosticLog?.Invoke("Changed station settings were saved through Agent.");
                }
                finally
                {
                    if (ownsLease)
                        await _agent.ReleaseLeaseAsync(leaseToken!, CancellationToken.None).ConfigureAwait(true);
                }
            }).ConfigureAwait(true);
    }

    public async Task SaveAiAsync()
    {
        await RunAsync(
            UiText.Get("SavingAiSettings"),
            async () =>
            {
                if (_serverAiSettings is not null)
                {
                    await SaveServerAiSettingsAsync().ConfigureAwait(true);
                    return;
                }
                AiProviderSettings settings = ToProviderSettings(CaptureServerAiSettings(), GetCredentialIdIfStored());
                if (!string.IsNullOrWhiteSpace(_pendingAiApiKey))
                {
                    string credentialId = WindowsCredentialManagerAiStore.BuildCredentialId(
                        AiProviderId);
                    _aiCredentialStore.Save(credentialId, _pendingAiApiKey);
                    settings = settings with { CredentialId = credentialId };
                    _pendingAiApiKey = string.Empty;
                }

                await _aiSettingsStore.SaveAsync(settings, _lifetime.Token).ConfigureAwait(true);
                ApplyAi(settings);
                _diagnosticLog?.Invoke(
                    UiText.Get("AISettingsSavedTheUserKeyIsStoredInWindowsCredentialManager"));
            }).ConfigureAwait(true);
    }

    public void SetPendingAiApiKey(string apiKey) =>
        _pendingAiApiKey = apiKey ?? string.Empty;

    public async Task DeleteAiKeyAsync()
    {
        await RunAsync(
            UiText.Get("DeletingAiKey"),
            async () =>
            {
                if (_serverAiSettings is not null)
                {
                    await SaveServerAiSettingsAsync(deleteCredential: true).ConfigureAwait(true);
                    return;
                }
                _aiCredentialStore.Delete(
                    WindowsCredentialManagerAiStore.BuildCredentialId(AiProviderId));
                _pendingAiApiKey = string.Empty;
                RefreshCredentialStatus();
            }).ConfigureAwait(true);
    }

    public async Task RunAiDryRunAsync()
    {
        await RunAsync(
            UiText.Get("RunningAiOfflineTest"),
            async () =>
            {
                OfflineDeterministicAiProvider provider = new();
                AiRobotSession session = new(
                    new OperatorProfile("XX0TEST"),
                    "XX1TEST",
                    provider);
                AiRobotStepResult result = await session.ProcessReceivedAsync(
                        "XX0TEST DE XX1TEST WX BK",
                        20,
                        _lifetime.Token)
                    .ConfigureAwait(true);
                AiRobotAuditEvent audit = result.Audit;
                AiDryRunSummary = UiText.Format(
                    "AiOfflineAuditSummary",
                    UiText.Get(audit.DecisionCode == "allowed" ? "PolicyAllowed" : "PolicyBlocked"),
                    UiText.Get(audit.ProviderUsesNetwork ? "StateTrue" : "StateFalse"),
                    audit.MessageCharacters,
                    audit.EstimatedDuration.TotalSeconds,
                    audit.SharedFacts);
                _diagnosticLog?.Invoke(
                    $"AI offline dry-run: {audit.DecisionCode}, network={audit.ProviderUsesNetwork}, " +
                    $"TX=false, chars={audit.MessageCharacters}.");
            }).ConfigureAwait(true);
    }

    public async Task TestAiConnectionAsync()
    {
        await RunAsync(
            UiText.Get("TestingAiConnection"),
            async () =>
            {
                if (_serverAiSettings is not null)
                {
                    await TestServerAiSettingsAsync().ConfigureAwait(true);
                    return;
                }
                AiProviderDescriptor descriptor = AiProviderCatalog.GetRequired(AiProviderId);
                string credentialId = WindowsCredentialManagerAiStore.BuildCredentialId(
                    AiProviderId);
                string? credential = !HasAiCredentialField ? null : string.IsNullOrWhiteSpace(_pendingAiApiKey)
                    ? _aiCredentialStore.Read(credentialId)
                    : _pendingAiApiKey;
                AiProviderConnectionResult result = await _aiConnectionTester.TestAsync(
                        new AiProviderClientOptions(
                            AiProviderId,
                            EmptyToNull(AiModel),
                            EmptyToNull(AiEndpoint),
                            credential,
                            AiGigaChatScope),
                        _lifetime.Token)
                    .ConfigureAwait(true);
                AiConnectionSummary = UiText.Format(
                    "AiConnectionTestSummary",
                    LocalizeAiProviderName(descriptor),
                    result.Elapsed.TotalSeconds,
                    result.ReplyCharacters);
                _diagnosticLog?.Invoke(
                    $"AI connection test: provider={result.ProviderId}, " +
                    $"elapsed_ms={result.Elapsed.TotalMilliseconds:0}, " +
                    $"reply_chars={result.ReplyCharacters}, tx=false.");
            }).ConfigureAwait(true);
    }

    private async Task RunAsync(string description, Func<Task> operation)
    {
        if (_disposed)
        {
            return;
        }

        IsBusy = true;
        LastOperationSucceeded = false;
        StatusMessage = description;
        try
        {
            await operation().ConfigureAwait(true);
            LastOperationSucceeded = true;
            StatusMessage = UiText.Format("OperationCompleted", description);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            StatusMessage = UiText.Get("OperationCancelled");
        }
        catch (OperationCanceledException)
        {
            StatusMessage = UiText.Get("SettingsOperationTimedOut");
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            StatusMessage = UiText.Get("SecretStoreUnavailable");
        }
        catch (Exception exception) when (exception is HttpRequestException or
            IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            StatusMessage = UiText.DescribeFailure(exception);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool TryValidateAiSettings(out string? error)
    {
        if (!int.TryParse(
                AiMaximumHistoryTurnsText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int maximumHistoryTurns) ||
            maximumHistoryTurns is < 1 or > 20)
        {
            error = UiText.Get("AIHistoryMustContainFromN1ToN20Turns");
            return false;
        }

        if (!TryParseRange(RobotExchangeTimeoutSecondsText, 5, 300, out _) ||
            !TryParseRange(RobotClosingTimeoutSecondsText, 5, 300, out _) ||
            !TryParseRange(RobotMaximumPhaseRetriesText, 0, 5, out _) ||
            !TryParseRange(RobotCooldownSecondsText, 1, 300, out _))
        {
            error = UiText.Get("RobotRetrySettingsInvalid");
            return false;
        }

        if (!int.TryParse(
                WorkedBeforeWindowHoursText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int workedBeforeWindowHours) ||
            workedBeforeWindowHours is < 0 or > 8_760)
        {
            error = UiText.Get("WorkedBeforeWindowInvalid");
            return false;
        }

        try
        {
            _ = AiProviderCatalog.GetRequired(AiProviderId);
        }
        catch (ArgumentException exception)
        {
            error = UiText.DescribeFailure(exception);
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryParseRange(
        string value,
        int minimum,
        int maximum,
        out int parsed) =>
        int.TryParse(
            value,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out parsed) &&
        parsed >= minimum &&
        parsed <= maximum;

    private void Apply(AgentSettingsResponse settings)
    {
        StationProfileSummary =
            UiText.Format(
                "StationSummary",
                settings.StationProfileName,
                settings.Hardware.RadioModel ?? settings.RadioModelId);
        if (settings.Operator is not null)
        {
            ApplyOperator(settings.Operator);
            _hasSavedOperator = true;
        }

        ApplyHardware(settings.Hardware);
    }

    private void ApplyHardware(AgentHardwareSettings hardware, bool applyTransmitBands = true)
    {
        HardwareSummary = hardware.PortName is null
            ? UiText.Format(
                "RadioComPortNotConfigured",
                hardware.RadioModel ?? UiText.Get("Radio"))
            : UiText.Format("RadioBaudDescription", hardware.RadioModel ?? UiText.Get("Radio"), hardware.PortName, hardware.BaudRate);
        AudioSummary = hardware.HasSavedAudioInput
            ? hardware.AudioInputDisplayName ?? UiText.Get("SavedUSBAudioInput")
            : UiText.Get("USBAudioInputIsNotConfigured");
        if (!applyTransmitBands) return;
        HashSet<string> selected = new(
            hardware.AllowedTransmitBands ?? [],
            StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> limits = (hardware.TransmitBandPowerLimits ?? [])
            .ToDictionary(
                static limit => limit.BandName,
                static limit => limit.MaximumRfPowerLevel,
                StringComparer.OrdinalIgnoreCase);
        foreach (TransmitBandSelectionItem band in TransmitBands)
        {
            band.IsSelected = selected.Contains(band.Name);
            band.SetMaximumRfPowerLevel(
                limits.TryGetValue(band.Name, out int limit)
                    ? limit
                    : TransmitPowerLimitPolicy.DefaultMaximumRfPowerLevel);
        }
        _savedTransmitLimits = TransmitBands.Where(static band => band.IsSelected)
            .ToDictionary(static band => band.Name, static band => band.MaximumRfPowerLevel,
                StringComparer.OrdinalIgnoreCase);
    }

    private void ApplyHardwareDiscovery(AgentHardwareDiscoveryResponse discovery)
    {
        _savedHardwareUnavailable =
            (!string.IsNullOrWhiteSpace(discovery.SavedPortName) &&
                !discovery.SerialPorts.Contains(discovery.SavedPortName, StringComparer.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(discovery.SavedAudioInputId) &&
                !discovery.AudioInputs.Any(input => input.Id == discovery.SavedAudioInputId));
        HardwareSerialPorts.Clear();
        foreach (string port in discovery.SerialPorts)
        {
            HardwareSerialPorts.Add(port);
        }
        if (!string.IsNullOrWhiteSpace(discovery.SavedPortName) &&
            !HardwareSerialPorts.Contains(discovery.SavedPortName))
            HardwareSerialPorts.Add(discovery.SavedPortName);

        HardwareAudioInputs.Clear();
        foreach (AgentAudioInputOption input in discovery.AudioInputs)
        {
            HardwareAudioInputs.Add(input);
        }
        if (!string.IsNullOrWhiteSpace(discovery.SavedAudioInputId) &&
            !HardwareAudioInputs.Any(input => input.Id == discovery.SavedAudioInputId))
            HardwareAudioInputs.Add(new AgentAudioInputOption(discovery.SavedAudioInputId,
                UiText.Get("SavedAudioInputUnavailable"), false));

        _savedHardwarePort = discovery.SavedPortName;
        HasCwAudioOutputSelection = discovery.CwAudioOutputs is not null;
        CwAudioOutputs.Clear();
        CwAudioOutputs.Add(new(string.Empty, UiText.Get("UsbCwReceiveOnly"), false));
        foreach (AgentAudioInputOption option in discovery.CwAudioOutputs ?? []) CwAudioOutputs.Add(option);
        _savedCwOutputId = discovery.SavedCwAudioOutputId ?? string.Empty;
        if (HasCwAudioOutputSelection && !CwAudioOutputs.Any(item => item.Id == _savedCwOutputId))
        {
            _savedHardwareUnavailable = true;
            CwAudioOutputs.Add(new(_savedCwOutputId, UiText.Get("UsbCwUnavailable"), false));
        }
        _savedCwOutputLevel = discovery.SavedCwAudioOutputLevelPercent;
        SelectedCwOutputId = _savedCwOutputId;
        CwOutputLevel = _savedCwOutputLevel;
        _savedHardwareAudioInputId = discovery.SavedAudioInputId;
        _savedHardwareBaudRate = discovery.SavedBaudRate;
        SelectedHardwarePort = discovery.SavedPortName ?? HardwareSerialPorts.FirstOrDefault();
        SelectedHardwareAudioInputId = discovery.SavedAudioInputId ??
            HardwareAudioInputs.FirstOrDefault(static input => input.IsDefault)?.Id ??
            HardwareAudioInputs.FirstOrDefault()?.Id;
        HardwareBaudRateText = discovery.SavedBaudRate.ToString(CultureInfo.InvariantCulture);
        HasHardwareDiscovery = true;
        OnPropertyChanged(nameof(HardwareSelectionStatus));
    }

    private bool HardwareProfileChanged() =>
        HasCwAudioOutputSelection && (_savedCwOutputId != SelectedCwOutputId || _savedCwOutputLevel != CwOutputLevel) ||
        !string.Equals(
            SelectedHardwarePort,
            _savedHardwarePort,
            StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(
            SelectedHardwareAudioInputId,
            _savedHardwareAudioInputId,
            StringComparison.Ordinal) ||
        !int.TryParse(
            HardwareBaudRateText,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int baudRate) ||
        baudRate != _savedHardwareBaudRate;

    private void ApplyAi(AiProviderSettings settings)
    {
        _aiProviderId = settings.ProviderId;
        OnPropertyChanged(nameof(AiProviderId));
        NotifyAiProviderFields();
        AiModel = settings.Model ?? string.Empty;
        AiEndpoint = settings.Endpoint ??
            AiProviderCatalog.GetRequired(settings.ProviderId).DefaultEndpoint ?? string.Empty;
        AiMaximumHistoryTurnsText = settings.MaximumHistoryTurns.ToString(
            CultureInfo.InvariantCulture);
        AiConversationStyle = settings.ConversationStyle;
        AiCustomInstructions = settings.CustomInstructions ?? string.Empty;
        AiRequestLimit = settings.MaximumRequestsPerSession.ToString(CultureInfo.InvariantCulture);
        AiOutputLimit = settings.MaximumOutputTokens.ToString(CultureInfo.InvariantCulture);
        AiRetryLimit = settings.MaximumRetries.ToString(CultureInfo.InvariantCulture);
        AiGigaChatScope = settings.GigaChatScope;
        AiShareName = settings.ShareName;
        AiShareQth = settings.ShareQth;
        AiShareLocator = settings.ShareLocator;
        AiShareCountry = settings.ShareCountry;
        AiShareCity = settings.ShareCity;
        AiPreviewEnabled = settings.PreviewEnabled;
        AiRobotEnabled = settings.Enabled;
        RefreshCredentialStatus();
    }

    private string? GetCredentialIdIfStored()
    {
        if (_serverAiSettings is not null || !HasAiCredentialField) return null;
        string credentialId = WindowsCredentialManagerAiStore.BuildCredentialId(AiProviderId);
        return _aiCredentialStore.Exists(credentialId) ? credentialId : null;
    }

    private void ApplyProviderDefaults()
    {
        AiProviderDescriptor provider = AiProviderCatalog.GetRequired(AiProviderId);
        AiEndpoint = provider.DefaultEndpoint ?? string.Empty;
        RefreshCredentialStatus();
    }

    private void RefreshCredentialStatus()
    {
        if (_serverAiSettings is not null) { RefreshServerAiCredentialStatus(); return; }
        AiProviderDescriptor provider = AiProviderCatalog.GetRequired(AiProviderId);
        if (provider.Authentication == AiProviderAuthentication.None)
        {
            AiCredentialStatus = UiText.Get("NoKeyIsRequired");
            return;
        }
        bool exists;
        try
        {
            exists = _aiCredentialStore.Exists(WindowsCredentialManagerAiStore.BuildCredentialId(AiProviderId));
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AiCredentialStatus = UiText.Get("SecretStoreUnavailable");
            return;
        }
        AiCredentialStatus = provider.RequiresCredential
            ? exists ? UiText.Get("KeySavedInWindowsCredentialManager") : UiText.Get("YourAPIKeyIsRequired")
            : exists ? UiText.Get("OptionalKeySaved") : UiText.Get("NoKeyIsRequired");
    }

    private string BuildEffectiveEndpointSummary()
    {
        try
        {
            AiProviderDescriptor provider = AiProviderCatalog.GetRequired(AiProviderId);
            if (provider.Protocol == AiProviderProtocol.Offline)
            {
                return UiText.Get("AiNetworkNotUsed");
            }

            Uri baseUri = AiEndpointPolicy.Resolve(provider, AiEndpoint);
            string route = provider.Protocol switch
            {
                AiProviderProtocol.AnthropicMessages => "messages",
                AiProviderProtocol.YandexResponses => "responses",
                AiProviderProtocol.OpenAiCompatible or AiProviderProtocol.GigaChat =>
                    "chat/completions",
                _ => string.Empty
            };
            Uri effective = string.IsNullOrEmpty(route)
                ? baseUri
                : AiEndpointPolicy.Append(baseUri, route);
            return UiText.Format("AiEffectiveRequest", effective.AbsoluteUri);
        }
        catch (AiProviderException)
        {
            return UiText.Get("AiInvalidBaseUrl");
        }
    }

    private int ParseCwWordsPerMinute() => int.TryParse(
            CwWordsPerMinuteText,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int wordsPerMinute) && wordsPerMinute is >= 6 and <= 48
        ? wordsPerMinute
        : 20;

    private bool TryCreateCwStylePreferences(
        out DesktopCwStylePreferences? preferences)
    {
        if (!int.TryParse(
                CwWordsPerMinuteText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int wordsPerMinute) || wordsPerMinute is < 6 or > 48)
        {
            preferences = null;
            return false;
        }

        preferences = new DesktopCwStylePreferences(
            wordsPerMinute,
            UseHumanizedCwTiming);
        return true;
    }

    private void ApplyCwStyle(DesktopCwStylePreferences preferences)
    {
        CwWordsPerMinuteText = preferences.WordsPerMinute
            .ToString(CultureInfo.InvariantCulture);
        UseHumanizedCwTiming = preferences.UseHumanizedTiming;
    }

    private void ApplyOperator(AgentOperatorProfile profile)
    {
        _savedOperator = profile;
        Callsign = profile.Callsign;
        OperatorName = profile.Name ?? string.Empty;
        Qth = profile.Qth ?? string.Empty;
        Locator = profile.Locator ?? string.Empty;
        Country = profile.Country ?? string.Empty;
        City = profile.City ?? string.Empty;
    }

    private static string? EmptyToNull(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pendingAiApiKey = string.Empty;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
