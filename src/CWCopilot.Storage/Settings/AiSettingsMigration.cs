using System.Text.Json;

namespace CWCopilot.Storage.Settings;

public static class AiSettingsMigration
{
    public const string NoticeFileName = "ai-migration.pending";

    /// <summary>Переносит только настройки того же локального профиля, сохраняя оригинал и ссылку на ключ.</summary>
    public static async Task ImportIfMissingAsync(string legacyFile, string stationSettingsDirectory,
        CancellationToken token = default)
    {
        string target = Path.Combine(stationSettingsDirectory, "ai-provider.json");
        if (File.Exists(target) || !File.Exists(legacyFile)) return;
        Directory.CreateDirectory(stationSettingsDirectory);
        string notice = Path.Combine(stationSettingsDirectory, NoticeFileName);
        string staging = target + $".{Guid.NewGuid():N}.migration";
        try
        {
            if (new FileInfo(legacyFile).Length > 64 * 1024)
                throw new InvalidDataException("Прежние настройки AI слишком велики.");
            AiProviderSettings settings = await new AiProviderSettingsStore(legacyFile).LoadAsync(token).ConfigureAwait(false);
            await new AiProviderSettingsStore(staging).SaveAsync(settings, token).ConfigureAwait(false);
            try { File.Move(staging, target, overwrite: false); }
            catch (IOException) when (File.Exists(target)) { return; }
            if (File.Exists(notice)) File.Delete(notice);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            // Ошибка старого AI-профиля не мешает приёму. В интерфейсе будет явное
            // сообщение; оригинальный файл не удаляется и ключи не изменяются.
            await File.WriteAllTextAsync(notice, "legacy_ai_import_failed", token).ConfigureAwait(false);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }
}
