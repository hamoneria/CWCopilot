using System.Text.Json;
using CWCopilot.Domain.Radio;

namespace CWCopilot.Storage.Settings;

public sealed class Icom7100SettingsStore(string filePath)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath = Path.GetFullPath(
        string.IsNullOrWhiteSpace(filePath)
            ? throw new ArgumentException("Settings path is required.", nameof(filePath))
            : filePath);

    public string FilePath => _filePath;

    public async Task<Icom7100Settings?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            return null;
        }

        await using FileStream stream = new(
            _filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        Icom7100Settings? settings = await JsonSerializer.DeserializeAsync<Icom7100Settings>(
                stream,
                JsonOptions,
                cancellationToken)
            .ConfigureAwait(false);
        if (settings is null)
        {
            throw new InvalidDataException("IC-7100 settings file is empty.");
        }

        return Normalize(settings);
    }

    public async Task SaveAsync(
        Icom7100Settings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings = Normalize(settings);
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
                bufferSize: 4096,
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

    private static Icom7100Settings Normalize(Icom7100Settings settings)
    {
        string[] bands = TransmitBandPolicy.Normalize(settings.AllowedTransmitBands);
        return settings with
        {
            AllowedTransmitBands = bands,
            MaximumRfPowerLevelsByBand = TransmitPowerLimitPolicy.Normalize(
                bands,
                settings.MaximumRfPowerLevelsByBand)
        };
    }
}
