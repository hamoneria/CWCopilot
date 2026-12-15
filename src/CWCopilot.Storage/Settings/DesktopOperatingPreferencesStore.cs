using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.Domain.Radio;

namespace CWCopilot.Storage.Settings;

public sealed class DesktopOperatingPreferencesStore(string filePath) : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _filePath = Path.GetFullPath(
        string.IsNullOrWhiteSpace(filePath)
            ? throw new ArgumentException("Settings path is required.", nameof(filePath))
            : filePath);
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private bool _disposed;

    public async Task<DesktopOperatingPreferences> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!File.Exists(_filePath))
        {
            return new DesktopOperatingPreferences();
        }

        await using FileStream stream = new(
            _filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        DesktopOperatingPreferences? preferences =
            await JsonSerializer.DeserializeAsync<DesktopOperatingPreferences>(
                    stream,
                    JsonOptions,
                    cancellationToken)
                .ConfigureAwait(false);
        return Validate(
            preferences ?? throw new InvalidDataException("Operating preferences are empty."));
    }

    public async Task SaveAsync(
        DesktopOperatingPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(preferences);
        preferences = Validate(preferences);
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

    internal static DesktopOperatingPreferences Validate(
        DesktopOperatingPreferences preferences)
    {
        if (string.IsNullOrWhiteSpace(preferences.LastBandName))
        {
            throw new InvalidDataException("Last band name is required.");
        }

        if (preferences.WordsPerMinute is < 6 or > 48)
        {
            throw new InvalidDataException("WPM must be between 6 and 48.");
        }

        if (preferences.WorkedBeforeWindowHours is < 0 or > 8_760)
        {
            throw new InvalidDataException(
                "Worked-before window must be between 0 and 8760 hours.");
        }

        if (preferences.RobotExchangeTimeoutSeconds is < 5 or > 300 ||
            preferences.RobotClosingTimeoutSeconds is < 5 or > 300 ||
            preferences.RobotMaximumPhaseRetries is < 0 or > 5 ||
            preferences.RobotCooldownSeconds is < 1 or > 300)
        {
            throw new InvalidDataException(
                "Robot retry and cooldown preferences are outside the allowed range.");
        }

        Dictionary<string, DesktopBandOperatingPreferences> bands =
            new(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, DesktopBandOperatingPreferences value) in preferences.Bands)
        {
            if (string.IsNullOrWhiteSpace(name) || value.FrequencyHz is < 100_000 or > 500_000_000 ||
                value.SquelchLevel is < 0 or > 255 ||
                value.RfPowerLevel is < 0 or > TransmitPowerLimitPolicy.FullScaleRfPowerLevel)
            {
                throw new InvalidDataException("Saved band operating preferences are invalid.");
            }

            bands[name.Trim()] = value;
        }

        return preferences with
        {
            LastBandName = preferences.LastBandName.Trim(),
            Bands = bands
        };
    }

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
