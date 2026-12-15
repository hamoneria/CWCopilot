using System.Text.Json;

namespace CWCopilot.Storage.Settings;

public sealed class DesktopLanguageSettingsStore(string filePath)
{
    private readonly string _filePath = Path.GetFullPath(filePath);

    public async Task<DesktopLanguageSettings> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            return new DesktopLanguageSettings();
        }
        try
        {
            await using FileStream stream = File.OpenRead(_filePath);
            DesktopLanguageSettings? settings =
                await JsonSerializer.DeserializeAsync<DesktopLanguageSettings>(
                        stream,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            return DesktopLanguageSettings.Validate(settings ?? new());
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            return new DesktopLanguageSettings();
        }
    }

    public async Task SaveAsync(
        DesktopLanguageSettings settings,
        CancellationToken cancellationToken = default)
    {
        settings = DesktopLanguageSettings.Validate(settings);
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        string temporary = _filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (FileStream stream = new(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(
                        stream,
                        settings,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
