namespace CWCopilot.Contracts;

public sealed record AgentAiSettings(
    bool Enabled = false,
    bool PreviewEnabled = false,
    string ProviderId = "offline-deterministic",
    string? Model = null,
    string? Endpoint = null,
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

public sealed record AgentAiSettingsResponse(AgentAiSettings Settings, bool HasCredential, string Revision,
    string? MigrationNotice = null);

public sealed record UpdateAgentAiSettingsRequest(AgentAiSettings Settings, string ExpectedRevision,
    string? ApiKey = null, bool DeleteCredential = false);

public sealed record TestAgentAiSettingsRequest(AgentAiSettings Settings, string? ApiKey = null);

public sealed record AgentAiTestResponse(double ElapsedSeconds, int ReplyCharacters);
