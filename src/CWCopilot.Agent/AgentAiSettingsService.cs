using System.Security.Cryptography;
using System.Text.Json;
using CWCopilot.AI;
using CWCopilot.Contracts;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Agent;

public sealed record AgentAiRuntimeSettings(AiConversationProviderHandle Provider, AiOperatorDisclosure Disclosure,
    int MaximumHistoryTurns, AiSessionPolicyOptions Policy);

/// <summary>Ключ остаётся на сервере. Клиент получает только факт его наличия.</summary>
public sealed class AgentAiSettingsService : IDisposable
{
    private readonly AiProviderSettingsStore _store;
    private readonly IAiCredentialStore _credentials;
    private readonly AiProviderConnectionTester _tester;
    private readonly string _migrationNoticePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string _version = Guid.NewGuid().ToString("N");

    public AgentAiSettingsService(CWCopilotDataPaths paths, IAiCredentialStore? credentials = null,
        AiProviderConnectionTester? tester = null)
    {
        _store = new(Path.Combine(paths.MachineSettingsDirectory, "ai-provider.json"));
        _migrationNoticePath = Path.Combine(paths.MachineSettingsDirectory, AiSettingsMigration.NoticeFileName);
        _credentials = credentials ?? new WindowsCredentialManagerAiStore();
        _tester = tester ?? new AiProviderConnectionTester();
    }

    public async Task<AgentAiSettingsResponse> ReadAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { return Describe(await _store.LoadAsync(token).ConfigureAwait(false)); }
        finally { _gate.Release(); }
    }

    public async Task<AgentAiSettingsResponse> SaveAsync(UpdateAgentAiSettingsRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request.Settings);
        Validate(request.Settings, request.ApiKey);
        if (request.DeleteCredential && !string.IsNullOrWhiteSpace(request.ApiKey))
            throw new ArgumentException("Нельзя одновременно заменить и удалить ключ.");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AgentAiSettingsResponse before = Describe(await _store.LoadAsync(token).ConfigureAwait(false));
            if (before.Revision != request.ExpectedRevision) throw new StationSessionConflictException();
            string id = WindowsCredentialManagerAiStore.BuildCredentialId(request.Settings.ProviderId);
            string? previousKey = _credentials.Read(id);
            bool changedKey = request.DeleteCredential || !string.IsNullOrWhiteSpace(request.ApiKey);
            try
            {
                if (request.DeleteCredential) _credentials.Delete(id);
                else if (!string.IsNullOrWhiteSpace(request.ApiKey)) _credentials.Save(id, request.ApiKey.Trim());
                AiProviderSettings settings = ToStored(request.Settings, _credentials.Exists(id) ? id : null);
                await _store.SaveAsync(settings, token).ConfigureAwait(false);
                _version = Guid.NewGuid().ToString("N");
                try { if (File.Exists(_migrationNoticePath)) File.Delete(_migrationNoticePath); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Сбой удаления подсказки не откатывает уже сохранённый ключ и профиль.
                }
                return Describe(settings);
            }
            catch
            {
                if (changedKey)
                {
                    if (previousKey is null) _credentials.Delete(id);
                    else _credentials.Save(id, previousKey);
                }
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<AgentAiTestResponse> TestAsync(TestAgentAiSettingsRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request.Settings);
        Validate(request.Settings, request.ApiKey);
        string? key;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            key = string.IsNullOrWhiteSpace(request.ApiKey)
                ? _credentials.Read(WindowsCredentialManagerAiStore.BuildCredentialId(request.Settings.ProviderId))
                : request.ApiKey.Trim();
        }
        finally { _gate.Release(); }
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        AiProviderConnectionResult result = await _tester.TestAsync(new(request.Settings.ProviderId,
            request.Settings.Model, request.Settings.Endpoint, key, request.Settings.GigaChatScope), timeout.Token)
            .ConfigureAwait(false);
        return new(result.Elapsed.TotalSeconds, result.ReplyCharacters);
    }

    public async Task<AgentAiRuntimeSettings>
        CreateRuntimeAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AiProviderSettings settings = await _store.LoadAsync(token).ConfigureAwait(false);
            if (!settings.Enabled)
                throw new AiProviderException("ai_server_not_configured", "Включите и настройте AI на сервере станции.");
            if (!settings.PreviewEnabled && settings.ConversationStyle != "formal" &&
                AiProviderCatalog.GetRequired(settings.ProviderId).Protocol != AiProviderProtocol.Offline)
                throw new AiProviderException("ai_privacy_permission_required", "Подтвердите разрешение отправлять принятый текст выбранному AI-провайдеру.");
            string? credential = settings.ConversationStyle != "formal" && settings.CredentialId is { } id ? _credentials.Read(id) : null;
            AiOperatorDisclosure disclosure = new(settings.ShareName, settings.ShareQth, settings.ShareLocator,
                settings.ShareCountry, settings.ShareCity);
            AiConversationProviderHandle provider = new AiConversationProviderFactory().Create(new(
                settings.ConversationStyle == "formal" ? "offline-deterministic" : settings.ProviderId,
                settings.Model, settings.Endpoint, credential, settings.GigaChatScope));
            // Настройки, разрешения и ключ сняты под одним gate. Provider целиком принадлежит вызывающему коду.
            return new(provider, disclosure, settings.MaximumHistoryTurns,
                new(settings.ConversationStyle, settings.CustomInstructions, settings.MaximumRequestsPerSession,
                    settings.MaximumOutputTokens, settings.MaximumRetries));
        }
        finally { _gate.Release(); }
    }

    private AgentAiSettingsResponse Describe(AiProviderSettings stored)
    {
        AgentAiSettings settings = new(stored.Enabled, stored.PreviewEnabled, stored.ProviderId, stored.Model,
            stored.Endpoint, stored.GigaChatScope, stored.ShareName, stored.ShareQth, stored.ShareLocator,
            stored.ShareCountry, stored.ShareCity, stored.MaximumHistoryTurns, stored.ConversationStyle, stored.CustomInstructions,
            stored.MaximumRequestsPerSession, stored.MaximumOutputTokens, stored.MaximumRetries);
        bool hasKey = _credentials.Exists(WindowsCredentialManagerAiStore.BuildCredentialId(stored.ProviderId));
        string revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { settings, hasKey, _version })));
        return new(settings, hasKey, revision, File.Exists(_migrationNoticePath) ? "legacy_ai_import_failed" : null);
    }

    private static AiProviderSettings ToStored(AgentAiSettings settings, string? credential) =>
        new(settings.Enabled, settings.PreviewEnabled, settings.ProviderId, settings.Model, settings.Endpoint,
            credential, settings.GigaChatScope, settings.ShareName, settings.ShareQth, settings.ShareLocator,
            settings.ShareCountry, settings.ShareCity, settings.MaximumHistoryTurns, settings.ConversationStyle, settings.CustomInstructions,
            settings.MaximumRequestsPerSession, settings.MaximumOutputTokens, settings.MaximumRetries);

    private static void Validate(AgentAiSettings settings, string? key)
    {
        if (settings.ProviderId is null || settings.ProviderId.Length > 80 || settings.Model?.Length > 256 ||
            settings.Endpoint?.Length > 2048 || settings.MaximumHistoryTurns is < 1 or > 20 || key?.Length > 8192 ||
            settings.GigaChatScope is not ("GIGACHAT_API_PERS" or "GIGACHAT_API_B2B" or "GIGACHAT_API_CORP") ||
            settings.ConversationStyle is not ("formal" or "chat" or "custom") ||
            settings.MaximumRequestsPerSession is < 1 or > 100 || settings.MaximumOutputTokens is < 64 or > 2048 ||
            settings.MaximumRetries is < 0 or > 2 || settings.CustomInstructions?.Length > 1000 ||
            settings.CustomInstructions?.Any(static c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) == true ||
            settings.ConversationStyle == "custom" && string.IsNullOrWhiteSpace(settings.CustomInstructions))
            throw new ArgumentException("Проверьте провайдера, модель и ограничения истории AI.");
        AiProviderDescriptor provider = AiProviderCatalog.GetRequired(settings.ProviderId);
        if (provider.Protocol != AiProviderProtocol.Offline) _ = AiEndpointPolicy.Resolve(provider, settings.Endpoint);
        if (key?.Any(char.IsControl) == true) throw new ArgumentException("Ключ не должен содержать переносы строки.");
    }

    public void Dispose() => _gate.Dispose();
}
