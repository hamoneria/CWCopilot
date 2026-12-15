using System.Globalization;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop.ViewModels;

public sealed partial class SettingsWindowViewModel
{
    private AgentAiSettingsResponse? _serverAiSettings;
    private bool _canEditServerAi;
    private string _aiConversationStyle = "chat";
    private string _aiCustomInstructions = string.Empty;
    private string _aiRequestLimit = "20";
    private string _aiOutputLimit = "256";
    private string _aiRetryLimit = "1";

    public bool SupportsAiPolicy { get; private set; }
    public bool UsesAiProvider => !SupportsAiPolicy || AiConversationStyle != "formal";
    public bool UsesCustomInstructions => SupportsAiPolicy && AiConversationStyle == "custom";
    public string AiConversationStyle
    {
        get => _aiConversationStyle;
        set
        {
            if (!SetField(ref _aiConversationStyle, value)) return;
            OnPropertyChanged(nameof(UsesCustomInstructions));
            OnPropertyChanged(nameof(UsesAiProvider));
        }
    }
    public string AiCustomInstructions { get => _aiCustomInstructions; set => SetField(ref _aiCustomInstructions, value); }
    public string AiRequestLimit { get => _aiRequestLimit; set => SetField(ref _aiRequestLimit, value); }
    public string AiOutputLimit { get => _aiOutputLimit; set => SetField(ref _aiOutputLimit, value); }
    public string AiRetryLimit { get => _aiRetryLimit; set => SetField(ref _aiRetryLimit, value); }

    public string AiSettingsScope => UiText.Get(_serverAiSettings is null ? "AiSettingsLocalScope" : "AiSettingsServerScope") +
        (_serverAiSettings?.MigrationNotice is null ? "" : "\n" + UiText.Get("AiSettingsMigrationFailed"));
    public bool CanEditAiSettings => _serverAiSettings is null || _canEditServerAi;

    private async Task<bool> LoadServerAiSettingsAsync()
    {
        if (_agent is not IAgentAiSettingsClient client) return false;
        AgentHealthResponse health = await _agent.GetHealthAsync(_lifetime.Token).ConfigureAwait(true);
        if (health.Capabilities?.Contains(AgentCapability.AiSettings, StringComparer.OrdinalIgnoreCase) != true) return false;
        SupportsAiPolicy = health.Capabilities.Contains(AgentCapability.AiConversationPolicy, StringComparer.OrdinalIgnoreCase);
        OnPropertyChanged(nameof(SupportsAiPolicy));
        OnPropertyChanged(nameof(UsesAiProvider));
        OnPropertyChanged(nameof(UsesCustomInstructions));
        _canEditServerAi = CanEditStation && (health.AccessRole.Equals("Operator", StringComparison.OrdinalIgnoreCase) ||
            health.AccessRole.Equals("Robot", StringComparison.OrdinalIgnoreCase));
        ApplyServerAi(await client.GetAiSettingsAsync(_lifetime.Token).ConfigureAwait(true));
        return true;
    }

    private AgentAiSettings CaptureServerAiSettings()
    {
        if (!int.TryParse(AiMaximumHistoryTurnsText, NumberStyles.None, CultureInfo.InvariantCulture, out int turns) ||
            turns is < 1 or > 20) throw new ArgumentException(UiText.Get("AIHistoryMustContainFromN1ToN20Turns"));
        if (AiConversationStyle is not ("formal" or "chat" or "custom") ||
            AiCustomInstructions.Length > 1000 || AiCustomInstructions.Any(static c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ||
            AiConversationStyle == "custom" && string.IsNullOrWhiteSpace(AiCustomInstructions))
            throw new ArgumentException(UiText.Get("AiStyleInvalid"));
        if (!TryParseRange(AiRequestLimit, 1, 100, out int requests) ||
            !TryParseRange(AiOutputLimit, 64, 2048, out int tokens) ||
            !TryParseRange(AiRetryLimit, 0, 2, out int retries))
            throw new ArgumentException(UiText.Get("AiLimitsInvalid"));
        return new(AiRobotEnabled, AiPreviewEnabled, AiProviderId, EmptyToNull(AiModel), EmptyToNull(AiEndpoint),
            AiGigaChatScope, AiShareName, AiShareQth, AiShareLocator, AiShareCountry, AiShareCity, turns,
            AiConversationStyle, EmptyToNull(AiCustomInstructions), requests, tokens, retries);
    }

    private static AiProviderSettings ToProviderSettings(AgentAiSettings settings, string? credentialId = null) =>
        new(settings.Enabled, settings.PreviewEnabled, settings.ProviderId, settings.Model, settings.Endpoint,
            credentialId, settings.GigaChatScope, settings.ShareName, settings.ShareQth, settings.ShareLocator,
            settings.ShareCountry, settings.ShareCity, settings.MaximumHistoryTurns, settings.ConversationStyle,
            settings.CustomInstructions, settings.MaximumRequestsPerSession, settings.MaximumOutputTokens, settings.MaximumRetries);

    private void ApplyServerAi(AgentAiSettingsResponse response)
    {
        _serverAiSettings = response;
        ApplyAi(ToProviderSettings(response.Settings));
        OnPropertyChanged(nameof(AiSettingsScope));
        OnPropertyChanged(nameof(CanEditAiSettings));
    }

    private async Task SaveServerAiSettingsAsync(bool deleteCredential = false)
    {
        AgentAiSettings settings = CaptureServerAiSettings();
        if (!_canEditServerAi)
        {
            if (deleteCredential || !string.IsNullOrEmpty(_pendingAiApiKey))
                throw new InvalidOperationException(UiText.Get("ObserverReadOnlyDetail"));
            return;
        }
        if (settings == _serverAiSettings!.Settings && _serverAiSettings.MigrationNotice is null &&
            string.IsNullOrEmpty(_pendingAiApiKey) && !deleteCredential) return;
        AgentAiSettingsResponse saved = await ((IAgentAiSettingsClient)_agent).UpdateAiSettingsAsync(
            new(settings, _serverAiSettings.Revision, deleteCredential ? null : EmptyToNull(_pendingAiApiKey), deleteCredential),
            _lifetime.Token).ConfigureAwait(true);
        _pendingAiApiKey = string.Empty;
        ApplyServerAi(saved);
    }

    private async Task TestServerAiSettingsAsync()
    {
        if (!_canEditServerAi) throw new InvalidOperationException(UiText.Get("ObserverReadOnlyDetail"));
        if (!UsesAiProvider)
        {
            AiConnectionSummary = UiText.Get("AiStyleFormal");
            return;
        }
        AgentAiTestResponse result = await ((IAgentAiSettingsClient)_agent).TestAiSettingsAsync(
            new(CaptureServerAiSettings(), EmptyToNull(_pendingAiApiKey)), _lifetime.Token).ConfigureAwait(true);
        AiConnectionSummary = UiText.Format("AiConnectionTestSummary",
            LocalizeAiProviderName(CWCopilot.AI.AiProviderCatalog.GetRequired(AiProviderId)),
            result.ElapsedSeconds, result.ReplyCharacters);
    }

    private void RefreshServerAiCredentialStatus()
    {
        bool required = CWCopilot.AI.AiProviderCatalog.GetRequired(AiProviderId).RequiresCredential;
        AiCredentialStatus = UiText.Get(_serverAiSettings!.Settings.ProviderId != AiProviderId
            ? required ? "AiServerKeyCheck" : "NoKeyIsRequired"
            : _serverAiSettings.HasCredential ? "AiServerKeySaved" : required ? "YourAPIKeyIsRequired" : "NoKeyIsRequired");
    }
}
