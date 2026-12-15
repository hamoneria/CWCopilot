using System.Text.Json;

namespace CWCopilot.Storage.Settings;

public sealed class AiProviderSettingsStore(string filePath)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath = Path.GetFullPath(
        string.IsNullOrWhiteSpace(filePath)
            ? throw new ArgumentException("Settings path is required.", nameof(filePath))
            : filePath);

    public async Task<AiProviderSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            return new AiProviderSettings();
        }

        await using FileStream stream = new(
            _filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        AiProviderSettings? settings = await JsonSerializer.DeserializeAsync<AiProviderSettings>(
                stream,
                JsonOptions,
                cancellationToken)
            .ConfigureAwait(false);
        return Validate(settings ?? throw new InvalidDataException("AI settings file is empty."));
    }

    public async Task SaveAsync(
        AiProviderSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings = Validate(settings);
        string? directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temporaryPath = _filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (FileStream stream = new(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static AiProviderSettings Validate(AiProviderSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.ProviderId))
        {
            throw new InvalidDataException("AI provider id is required.");
        }

        if (settings.MaximumHistoryTurns is < 1 or > 20)
        {
            throw new InvalidDataException("AI history limit must be between 1 and 20 turns.");
        }

        if (settings.ConversationStyle is not ("formal" or "chat" or "custom") ||
            settings.MaximumRequestsPerSession is < 1 or > 100 || settings.MaximumOutputTokens is < 64 or > 2048 ||
            settings.MaximumRetries is < 0 or > 2 || settings.CustomInstructions?.Length > 1000 ||
            settings.CustomInstructions?.Any(static character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')) == true ||
            settings.ConversationStyle == "custom" && string.IsNullOrWhiteSpace(settings.CustomInstructions))
            throw new InvalidDataException("Проверьте стиль общения и ограничения запросов AI.");

        string? credentialId = NormalizeOptional(settings.CredentialId);
        if (credentialId is not null &&
            !credentialId.All(static character =>
                char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.'))
        {
            throw new InvalidDataException("AI credential id is invalid.");
        }

        string gigaChatScope = string.IsNullOrWhiteSpace(settings.GigaChatScope)
            ? "GIGACHAT_API_PERS"
            : settings.GigaChatScope.Trim().ToUpperInvariant();
        if (gigaChatScope is not (
            "GIGACHAT_API_PERS" or "GIGACHAT_API_B2B" or "GIGACHAT_API_CORP"))
        {
            throw new InvalidDataException("GigaChat API scope is invalid.");
        }

        return settings with
        {
            ProviderId = settings.ProviderId.Trim().ToLowerInvariant(),
            Model = NormalizeOptional(settings.Model),
            Endpoint = NormalizeOptional(settings.Endpoint),
            CredentialId = credentialId,
            GigaChatScope = gigaChatScope,
            CustomInstructions = NormalizeOptional(settings.CustomInstructions)
        };
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
