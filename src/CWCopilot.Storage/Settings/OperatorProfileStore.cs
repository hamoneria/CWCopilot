using System.Text.Json;
using CWCopilot.Domain.Operators;

namespace CWCopilot.Storage.Settings;

public sealed class OperatorProfileStore(string filePath)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath = ValidatePath(filePath);

    public async Task<OperatorProfile?> LoadAsync(CancellationToken cancellationToken = default)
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
        StoredOperatorProfile? stored = await JsonSerializer.DeserializeAsync<StoredOperatorProfile>(
                stream,
                JsonOptions,
                cancellationToken)
            .ConfigureAwait(false);
        if (stored is null)
        {
            throw new InvalidDataException("Operator profile file is empty.");
        }

        return new OperatorProfile(
            stored.Callsign,
            stored.Name,
            stored.Qth,
            stored.Locator,
            stored.Country,
            stored.City);
    }

    public async Task SaveAsync(
        OperatorProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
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
                StoredOperatorProfile stored = new(
                    profile.Callsign,
                    profile.Name,
                    profile.Qth,
                    profile.Locator,
                    profile.Country,
                    profile.City);
                await JsonSerializer.SerializeAsync(stream, stored, JsonOptions, cancellationToken)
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

    private static string ValidatePath(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return Path.GetFullPath(value);
    }

    private sealed record StoredOperatorProfile(
        string Callsign,
        string? Name,
        string? Qth,
        string? Locator,
        string? Country,
        string? City);
}
