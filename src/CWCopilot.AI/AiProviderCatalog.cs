namespace CWCopilot.AI;

public enum AiProviderProtocol
{
    Offline,
    OpenAiCompatible,
    AnthropicMessages,
    YandexResponses,
    GigaChat
}

public enum AiProviderAuthentication
{
    None,
    BearerApiKey,
    AnthropicApiKey,
    YandexApiKey,
    GigaChatAuthorizationKey,
    OptionalBearerToken
}

public sealed record AiProviderDescriptor(
    string Id,
    string DisplayName,
    AiProviderProtocol Protocol,
    AiProviderAuthentication Authentication,
    string? DefaultEndpoint,
    bool IsLocal,
    bool AllowsCustomEndpoint)
{
    public bool RequiresCredential => Authentication is not (
        AiProviderAuthentication.None or AiProviderAuthentication.OptionalBearerToken);
}

public static class AiProviderCatalog
{
    public static IReadOnlyList<AiProviderDescriptor> Providers { get; } =
    [
        new(
            "offline-deterministic",
            "CWCopilot offline test",
            AiProviderProtocol.Offline,
            AiProviderAuthentication.None,
            null,
            IsLocal: true,
            AllowsCustomEndpoint: false),
        new(
            "openai",
            "OpenAI",
            AiProviderProtocol.OpenAiCompatible,
            AiProviderAuthentication.BearerApiKey,
            "https://api.openai.com/v1",
            IsLocal: false,
            AllowsCustomEndpoint: false),
        new(
            "anthropic",
            "Anthropic Claude",
            AiProviderProtocol.AnthropicMessages,
            AiProviderAuthentication.AnthropicApiKey,
            "https://api.anthropic.com/v1",
            IsLocal: false,
            AllowsCustomEndpoint: false),
        new(
            "deepseek",
            "DeepSeek",
            AiProviderProtocol.OpenAiCompatible,
            AiProviderAuthentication.BearerApiKey,
            "https://api.deepseek.com",
            IsLocal: false,
            AllowsCustomEndpoint: false),
        new(
            "yandex",
            "YandexGPT",
            AiProviderProtocol.YandexResponses,
            AiProviderAuthentication.YandexApiKey,
            "https://ai.api.cloud.yandex.net/v1",
            IsLocal: false,
            AllowsCustomEndpoint: false),
        new(
            "gigachat",
            "GigaChat",
            AiProviderProtocol.GigaChat,
            AiProviderAuthentication.GigaChatAuthorizationKey,
            "https://api.giga.chat/v1",
            IsLocal: false,
            AllowsCustomEndpoint: false),
        new(
            "ollama",
            "Ollama (local)",
            AiProviderProtocol.OpenAiCompatible,
            AiProviderAuthentication.None,
            "http://127.0.0.1:11434/v1",
            IsLocal: true,
            AllowsCustomEndpoint: true),
        new(
            "lmstudio",
            "LM Studio (local)",
            AiProviderProtocol.OpenAiCompatible,
            AiProviderAuthentication.OptionalBearerToken,
            "http://127.0.0.1:1234/v1",
            IsLocal: true,
            AllowsCustomEndpoint: true),
        new(
            "llamacpp",
            "llama.cpp server (local)",
            AiProviderProtocol.OpenAiCompatible,
            AiProviderAuthentication.None,
            "http://127.0.0.1:8080/v1",
            IsLocal: true,
            AllowsCustomEndpoint: true),
        new(
            "openai-compatible",
            "Other OpenAI-compatible server",
            AiProviderProtocol.OpenAiCompatible,
            AiProviderAuthentication.OptionalBearerToken,
            null,
            IsLocal: false,
            AllowsCustomEndpoint: true)
    ];

    public static AiProviderDescriptor GetRequired(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        return Providers.FirstOrDefault(provider =>
                provider.Id.Equals(providerId.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Unknown AI provider.", nameof(providerId));
    }
}
