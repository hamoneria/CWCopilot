using System.Globalization;
using CWCopilot.AI;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Domain.Operators;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop.ViewModels;

public sealed partial class SettingsWindowViewModel
{
    private List<string>? _confirmedSavedSections;

    public async Task<bool> SaveAllAsync()
    {
        if (_confirmedSavedSections is not null || _disposed) return false;
        _confirmedSavedSections = [];
        try
        {
            DesktopCwStylePreferences? cwStyle = null;
            DesktopCwStylePreferences? previousCwStyle = null;
            DesktopOperatingPreferences? operating = null;
            bool operatingChanged = false;
            bool aiChanged = false;
            await RunAsync(UiText.Get("SettingsValidatingAll"), async () =>
            {
                if (!TryCreateCwStylePreferences(out cwStyle))
                    throw new ArgumentException(UiText.Get("CWSpeedMustBeAnIntegerFromN6ToN48WPM"));
                if (!TryValidateAiSettings(out string? validationError))
                    throw new ArgumentException(validationError);
                if (CanEditStation) _ = CreateStationSavePlan();
                ValidateAiSaveInput();
                AgentAiSettings currentAi = CaptureServerAiSettings();
                if (_serverAiSettings is not null)
                {
                    aiChanged = CanEditAiSettings && (NormalizeAiDraft(currentAi) !=
                        NormalizeAiDraft(_serverAiSettings.Settings) || !string.IsNullOrWhiteSpace(_pendingAiApiKey));
                }
                else
                {
                    AiProviderSettings savedAi = await _aiSettingsStore.LoadAsync(_lifetime.Token).ConfigureAwait(true);
                    AgentAiSettings previousAi = new(savedAi.Enabled, savedAi.PreviewEnabled, savedAi.ProviderId,
                        savedAi.Model, savedAi.Endpoint, savedAi.GigaChatScope, savedAi.ShareName, savedAi.ShareQth,
                        savedAi.ShareLocator, savedAi.ShareCountry, savedAi.ShareCity, savedAi.MaximumHistoryTurns,
                        savedAi.ConversationStyle, savedAi.CustomInstructions, savedAi.MaximumRequestsPerSession,
                        savedAi.MaximumOutputTokens, savedAi.MaximumRetries);
                    aiChanged = NormalizeAiDraft(currentAi) != NormalizeAiDraft(previousAi) ||
                        !string.IsNullOrWhiteSpace(_pendingAiApiKey);
                }
                if (_cwStylePreferencesStore is not null)
                    previousCwStyle = await _cwStylePreferencesStore.LoadAsync(_lifetime.Token).ConfigureAwait(true);
                if (_operatingPreferencesStore is not null)
                {
                    DesktopOperatingPreferences previous = await _operatingPreferencesStore.LoadAsync(_lifetime.Token)
                        .ConfigureAwait(true);
                    operating = previous with
                    {
                        WorkedBeforeWindowHours = int.Parse(WorkedBeforeWindowHoursText, CultureInfo.InvariantCulture),
                        RobotExchangeTimeoutSeconds = int.Parse(RobotExchangeTimeoutSecondsText, CultureInfo.InvariantCulture),
                        RobotClosingTimeoutSeconds = int.Parse(RobotClosingTimeoutSecondsText, CultureInfo.InvariantCulture),
                        RobotMaximumPhaseRetries = int.Parse(RobotMaximumPhaseRetriesText, CultureInfo.InvariantCulture),
                        RobotCooldownSeconds = int.Parse(RobotCooldownSecondsText, CultureInfo.InvariantCulture)
                    };
                    operatingChanged = previous != operating;
                }
            }).ConfigureAwait(true);
            if (!LastOperationSucceeded) return CompleteSaveReport();

            await SaveAsync().ConfigureAwait(true);
            if (!LastOperationSucceeded) return CompleteSaveReport();

            if (aiChanged)
            {
                bool hadPendingCredential = !string.IsNullOrWhiteSpace(_pendingAiApiKey);
                await SaveAiAsync().ConfigureAwait(true);
                if (hadPendingCredential && string.IsNullOrEmpty(_pendingAiApiKey))
                    RecordSavedSection("SettingsSavedAiCredential");
                if (!LastOperationSucceeded) return CompleteSaveReport();
                RecordSavedSection("SettingsSavedAi");
            }
            if (_cwStylePreferencesStore is not null && cwStyle != previousCwStyle)
            {
                await RunAsync(UiText.Get("SavingCwStyle"), async () =>
                {
                    await _cwStylePreferencesStore.SaveAsync(cwStyle!, _lifetime.Token).ConfigureAwait(true);
                    ApplyCwStyle(cwStyle!);
                    RecordSavedSection("SettingsSavedCwStyle");
                }).ConfigureAwait(true);
                if (!LastOperationSucceeded) return CompleteSaveReport();
            }
            if (_operatingPreferencesStore is not null && operatingChanged)
            {
                await RunAsync(UiText.Get("SavingOperatingPreferences"), async () =>
                {
                    await _operatingPreferencesStore.SaveAsync(operating!, _lifetime.Token).ConfigureAwait(true);
                    RecordSavedSection("SettingsSavedOperating");
                }).ConfigureAwait(true);
            }
            return CompleteSaveReport();
        }
        finally
        {
            _confirmedSavedSections = null;
        }
    }

    private void ValidateAiSaveInput()
    {
        if (!CanEditAiSettings)
        {
            if (!string.IsNullOrEmpty(_pendingAiApiKey))
                throw new InvalidOperationException(UiText.Get("ObserverReadOnlyDetail"));
            return;
        }
        if (AiProviderId.Length > 80 || AiModel.Length > 256 || AiEndpoint.Length > 2048 ||
            _pendingAiApiKey.Length > 8192 || _pendingAiApiKey.Any(char.IsControl))
            throw new ArgumentException(UiText.Get("SettingsAiInputInvalid"));
        if (AiGigaChatScope is not ("GIGACHAT_API_PERS" or "GIGACHAT_API_B2B" or "GIGACHAT_API_CORP"))
            throw new ArgumentException(UiText.Get("SettingsAiScopeInvalid"));
        AiProviderDescriptor provider = AiProviderCatalog.GetRequired(AiProviderId);
        if (provider.Protocol != AiProviderProtocol.Offline)
        {
            try { _ = AiEndpointPolicy.Resolve(provider, AiEndpoint); }
            catch (AiProviderException exception) { throw new ArgumentException(UiText.Get("AiInvalidBaseUrl"), exception); }
        }
    }

    private static AgentAiSettings NormalizeAiDraft(AgentAiSettings settings) => settings with
    {
        Endpoint = EmptyToNull(settings.Endpoint ?? string.Empty) ?? AiProviderCatalog.GetRequired(settings.ProviderId).DefaultEndpoint
    };

    private bool CompleteSaveReport()
    {
        string saved = string.Join(", ", _confirmedSavedSections!);
        if (!LastOperationSucceeded)
        {
            if (saved.Length > 0) StatusMessage = UiText.Format("SettingsPartiallySaved", saved, StatusMessage);
            return false;
        }
        StatusMessage = saved.Length == 0 ? UiText.Get("SettingsNothingChanged") : UiText.Format("SettingsSavedSections", saved);
        return true;
    }

    private void RecordSavedSection(string resourceName) => _confirmedSavedSections?.Add(UiText.Get(resourceName));

    private StationSavePlan CreateStationSavePlan()
    {
        bool operatorProvided = !string.IsNullOrWhiteSpace(Callsign) || !string.IsNullOrWhiteSpace(OperatorName) ||
            !string.IsNullOrWhiteSpace(Qth) || !string.IsNullOrWhiteSpace(Locator) ||
            !string.IsNullOrWhiteSpace(Country) || !string.IsNullOrWhiteSpace(City);
        AgentOperatorProfile? requestedOperator = null;
        if (_hasSavedOperator || operatorProvided)
        {
            if (string.IsNullOrWhiteSpace(Callsign)) throw new ArgumentException(UiText.Get("OperatorCallsignRequired"));
            OperatorProfile normalized = new(Callsign, OperatorName, Qth, Locator, Country, City);
            requestedOperator = new(normalized.Callsign, normalized.Name, normalized.Qth,
                normalized.Locator, normalized.Country, normalized.City);
        }
        UpdateHardwareProfileRequest? hardware = null;
        if (HasHardwareDiscovery && HardwareProfileChanged())
        {
            if (!int.TryParse(HardwareBaudRateText, NumberStyles.None, CultureInfo.InvariantCulture, out int baudRate) ||
                baudRate is < 300 or > 921_600) throw new ArgumentException(UiText.Get("CATSpeedMustBeFromN300ToN921600"));
            if (string.IsNullOrWhiteSpace(SelectedHardwarePort) || string.IsNullOrWhiteSpace(SelectedHardwareAudioInputId))
                throw new ArgumentException(UiText.Get("SelectTheCOMPortAndUSBAudioInputNearAgent"));
            bool changeOutput = HasCwAudioOutputSelection &&
                (_savedCwOutputId != SelectedCwOutputId || _savedCwOutputLevel != CwOutputLevel);
            hardware = new(SelectedHardwarePort, baudRate, SelectedHardwareAudioInputId,
                changeOutput ? SelectedCwOutputId : null, changeOutput ? CwOutputLevel : null);
        }
        AgentTransmitBandPowerLimit[] limits = TransmitBands.Where(static item => item.IsSelected)
            .Select(static item => new AgentTransmitBandPowerLimit(item.Name, item.MaximumRfPowerLevel)).ToArray();
        bool limitsChanged = limits.Length != _savedTransmitLimits.Count || limits.Any(limit =>
            !_savedTransmitLimits.TryGetValue(limit.BandName, out int saved) || saved != limit.MaximumRfPowerLevel);
        return new(requestedOperator, requestedOperator != _savedOperator, hardware, limits, limitsChanged);
    }

    private sealed record StationSavePlan(AgentOperatorProfile? Operator, bool OperatorChanged,
        UpdateHardwareProfileRequest? Hardware, AgentTransmitBandPowerLimit[] TransmitLimits, bool TransmitLimitsChanged);
}
