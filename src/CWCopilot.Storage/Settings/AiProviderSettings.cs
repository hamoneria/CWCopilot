namespace CWCopilot.Storage.Settings;

public sealed record AiProviderSettings(
    bool Enabled = false,
    bool PreviewEnabled = false,
    string ProviderId = "offline-deterministic",
    string? Model = null,
    string? Endpoint = null,
    string? CredentialId = null,
    string GigaChatScope = "GIGACHAT_API_PERS",
    bool ShareName = false,
    bool ShareQth = false,
    bool ShareLocator = false,
    bool ShareCountry = false,
    bool ShareCity = false,
    int MaximumHistoryTurns = 6,
    string ConversationStyle = "chat",
    string? CustomInstructions = null,
    int MaximumRequestsPerSession = 20,
    int MaximumOutputTokens = 256,
    int MaximumRetries = 1);
