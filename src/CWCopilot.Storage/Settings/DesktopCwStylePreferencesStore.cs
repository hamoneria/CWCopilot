using System.Text.Json;

namespace CWCopilot.Storage.Settings;

public sealed class DesktopCwStylePreferencesStore(string filePath) : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _filePath = Path.GetFullPath(
        string.IsNullOrWhiteSpace(filePath)
            ? throw new ArgumentException("Settings path is required.", nameof(filePath))
            : filePath);
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private bool _disposed;

    public static string ResolveFilePath(string clientSettingsDirectory, string? sharedSettingsDirectory)
    {
        string clientStyle = Path.Combine(clientSettingsDirectory, "cw-style.json");
        return sharedSettingsDirectory is null || File.Exists(clientStyle)
            ? clientStyle
            : Path.Combine(sharedSettingsDirectory, "cw-style.json");
    }

    public async Task<DesktopCwStylePreferences?> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!File.Exists(_filePath))
        {
            return null;
        }

        await using FileStream stream = new(
            _filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        DesktopCwStylePreferences? preferences =
            await JsonSerializer.DeserializeAsync<DesktopCwStylePreferences>(
                    stream,
                    JsonOptions,
                    cancellationToken)
                .ConfigureAwait(false);
        return Validate(
            preferences ?? throw new InvalidDataException("CW style preferences are empty."));
    }

    public async Task SaveAsync(
        DesktopCwStylePreferences preferences,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        preferences = Validate(
            preferences ?? throw new ArgumentNullException(nameof(preferences)));
        await _saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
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
                    await JsonSerializer.SerializeAsync(
                            stream,
                            preferences,
                            JsonOptions,
                            cancellationToken)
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
        finally
        {
            _saveLock.Release();
        }
    }

    private static DesktopCwStylePreferences Validate(DesktopCwStylePreferences preferences) =>
        preferences.WordsPerMinute is >= 6 and <= 48
            ? preferences
            : throw new InvalidDataException("CW speed must be between 6 and 48 WPM.");

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _saveLock.Dispose();
    }
}
