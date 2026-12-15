using System.Text.Json;

namespace CWCopilot.Storage.Notifications;

public sealed class NotificationSettingsStore(string filePath) : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };
    private readonly string _filePath = Path.GetFullPath(
        string.IsNullOrWhiteSpace(filePath)
            ? throw new ArgumentException("Settings path is required.", nameof(filePath))
            : filePath);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<NotificationSettings> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_filePath))
            {
                return new NotificationSettings();
            }

            await using FileStream stream = new(
                _filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous);
            NotificationSettings? settings = await JsonSerializer.DeserializeAsync<NotificationSettings>(
                    stream,
                    JsonOptions,
                    cancellationToken)
                .ConfigureAwait(false);
            return Validate(settings ?? throw new InvalidDataException(
                "Notification settings are empty."));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(
        NotificationSettings settings,
        CancellationToken cancellationToken = default)
    {
        settings = Validate(settings);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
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
                            JsonOptions,
                            cancellationToken)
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
        finally
        {
            _gate.Release();
        }
    }

    public static NotificationSettings Validate(NotificationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Version != 1 ||
            settings.DuplicateWindowSeconds is < 0 or > 3600 ||
            settings.DigestIntervalMinutes is < 1 or > 1440)
        {
            throw new InvalidDataException("Unsupported notification settings.");
        }

        NotificationDestinationSettings[] destinations = settings.EffectiveDestinations.ToArray();
        if (destinations.Length > 32 ||
            destinations.Select(static item => item.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != destinations.Length)
        {
            throw new InvalidDataException("Notification destination identifiers must be unique.");
        }

        foreach (NotificationDestinationSettings destination in destinations)
        {
            if (!Enum.IsDefined(destination.Transport) ||
                HasUnknownEventFlags(destination.Events) ||
                string.IsNullOrWhiteSpace(destination.Id) ||
                string.IsNullOrWhiteSpace(destination.Name) ||
                string.IsNullOrWhiteSpace(destination.Target) ||
                destination.MinimumIntervalSeconds is < 0 or > 3600 ||
                destination.SmtpPort is < 1 or > 65535)
            {
                throw new InvalidDataException("Notification destination is invalid.");
            }

            if (destination.Transport == NotificationTransportKind.Telegram &&
                !string.IsNullOrWhiteSpace(destination.Topic) &&
                (!int.TryParse(
                    destination.Topic,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out int topic) ||
                 topic <= 0))
            {
                throw new InvalidDataException(
                    "Telegram topic must be a positive integer.");
            }

            if (destination.Transport == NotificationTransportKind.Max &&
                destination.Target.Contains(':') &&
                !destination.Target.StartsWith("chat:", StringComparison.OrdinalIgnoreCase) &&
                !destination.Target.StartsWith("user:", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "MAX target must use chat:ID or user:ID.");
            }
        }

        return settings with { Destinations = destinations };
    }

    private static bool HasUnknownEventFlags(NotificationEventKinds value)
    {
        NotificationEventKinds known = NotificationEventKinds.None;
        foreach (NotificationEventKinds flag in Enum.GetValues<NotificationEventKinds>())
        {
            known |= flag;
        }
        return (value & ~known) != 0;
    }

    public void Dispose() => _gate.Dispose();
}
