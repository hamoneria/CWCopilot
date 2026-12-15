using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Radio;
using CWCopilot.Storage.Adif;

namespace CWCopilot.Storage.Settings;

/// <summary>Переносит только разрешённые данные. Каталог профилей — атомарная точка публикации импорта.</summary>
public sealed class ProfileBackupService(string productRoot, Action<StationAutomationSettings> validateAutomation)
{
    public const int MaximumArchiveBytes = 64 * 1024 * 1024;
    private const int MaximumSettingsBytes = 2 * 1024 * 1024;
    private readonly string _root = Path.GetFullPath(productRoot);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        MaxDepth = 32,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    private static readonly JsonSerializerOptions ArchiveOptions = new(JsonOptions)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };
    private static readonly JsonSerializerOptions DiskOptions = new(JsonOptions) { PropertyNamingPolicy = null };

    public async Task<ProfileBackupArchive> CaptureAsync(LaunchProfile profile, CancellationToken cancellationToken = default)
    {
        LaunchProfileStore.Validate(profile);
        EnsureNoLinks(_root);
        string client = Path.Combine(_root, "clients", profile.Id, "settings");
        DesktopLanguageSettings? language = await ReadOptionalAsync<DesktopLanguageSettings>(Path.Combine(client, "language.json"), cancellationToken).ConfigureAwait(false);
        DesktopCwStylePreferences? style = await ReadOptionalAsync<DesktopCwStylePreferences>(
            DesktopCwStylePreferencesStore.ResolveFilePath(client, Path.Combine(_root, "settings")), cancellationToken).ConfigureAwait(false);
        List<ProfileBackupStation> stations = [];
        int active = 0;
        if (profile.Role != LaunchRole.Client)
        {
            string stationRoot = Path.Combine(_root, profile.Training ? "training" : "stations", profile.Id);
            string settings = Path.Combine(stationRoot, "settings");
            StationCatalog? catalog = await ReadOptionalAsync<StationCatalog>(Path.Combine(settings, "station-profiles.json"), cancellationToken).ConfigureAwait(false);
            if (catalog is null)
            {
                Icom7100Settings? hardware = await ReadOptionalAsync<Icom7100Settings>(Path.Combine(settings, "ic7100.json"), cancellationToken).ConfigureAwait(false);
                ProfileBackupOperator? operatorProfile = await ReadOptionalAsync<ProfileBackupOperator>(Path.Combine(settings, "operator.json"), cancellationToken).ConfigureAwait(false);
                if (hardware is not null || operatorProfile is not null)
                    catalog = new(1, "default", [new("default", profile.Name, profile.Training ? "training-radio" : "icom-ic7100", operatorProfile, hardware ?? new())]);
            }
            if (catalog is not null)
            {
                ValidateCatalog(catalog);
                string? serverId = await ReadTextOptionalAsync(Path.Combine(settings, "server-id.txt"), 128, cancellationToken).ConfigureAwait(false);
                foreach (StationEntry station in catalog.Profiles)
                {
                    if (station.Id == catalog.ActiveProfileId) active = stations.Count;
                    string journal = Path.Combine(stationRoot, "logbook", station.Id == "default" ? "cwcopilot.adi" : $"cwcopilot-{station.Id}.adi");
                    string? adif = await ReadTextOptionalAsync(journal, AdifDocument.MaximumLength, cancellationToken).ConfigureAwait(false);
                    int count = adif is null ? 0 : AdifDocument.Parse(adif).Records.Count;
                    StationAutomationSettings? automation = await ReadAutomationAsync(settings, station.Id, cancellationToken).ConfigureAwait(false);
                    string preferenceKey = BuildPreferenceKey($"{serverId?.Trim() ?? profile.Id}|{station.Id}");
                    DesktopOperatingPreferences? preferences = await ReadOptionalAsync<DesktopOperatingPreferences>(
                        Path.Combine(_root, "preferences", $"operating-{preferenceKey}.json"), cancellationToken).ConfigureAwait(false);
                    stations.Add(new(station.Name, profile.Training ? "training-radio" : station.RadioModelId, station.Operator, PortableHardware(station.Hardware), adif, count, automation, preferences));
                }
            }
        }
        ProfileBackupDocument document = new(1, DateTimeOffset.UtcNow,
            new(profile.Name, profile.Role, profile.Training, profile.HostsTrainingRoom, profile.MonitorOnly,
                profile.ServerUrl, profile.RoomUrl, profile.AccessMode, profile.RustDeskCompatibilityRelay is true),
            active, stations.ToArray(), language, style);
        Validate(document);
        return new(document);
    }

    public async Task WriteAsync(ProfileBackupArchive archive, string destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        Validate(archive.Document);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(archive.Document, ArchiveOptions);
        if (bytes.Length > MaximumArchiveBytes) throw InvalidArchive();
        string path = Path.GetFullPath(destination);
        EnsureNoLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (FileStream output = new(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using (ZipArchive zip = new(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    ZipArchiveEntry entry = zip.CreateEntry("profile.json", CompressionLevel.Optimal);
                    await using Stream content = entry.Open();
                    await content.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                }
                output.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public async Task<ProfileBackupArchive> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        EnsureNoLinks(Path.GetFullPath(path));
        try
        {
            await using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length is <= 0 or > MaximumArchiveBytes) throw InvalidArchive();
            using ZipArchive zip = new(input, ZipArchiveMode.Read);
            if (zip.Entries.Count != 1 || zip.Entries[0].FullName != "profile.json" ||
                zip.Entries[0].Length is <= 0 or > MaximumArchiveBytes) throw InvalidArchive();
            await using Stream entry = zip.Entries[0].Open();
            byte[] bytes = await ReadBoundedAsync(entry, MaximumArchiveBytes, cancellationToken).ConfigureAwait(false);
            ProfileBackupDocument document = JsonSerializer.Deserialize<ProfileBackupDocument>(bytes, ArchiveOptions) ?? throw InvalidArchive();
            Validate(document);
            return new(document);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or OverflowException)
        { throw InvalidArchive(); }
    }

    public async Task<LaunchProfile> ImportAsync(ProfileBackupArchive archive, LaunchProfileStore catalogStore,
        long expectedRevision, int port, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(catalogStore);
        if (!Path.GetFullPath(catalogStore.DirectoryPath).Equals(Path.Combine(_root, "settings"), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Каталог профилей находится вне выбранного хранилища.", nameof(catalogStore));
        Validate(archive.Document);
        EnsureNoLinks(_root);
        LaunchProfileCatalog catalog = catalogStore.Load();
        if (catalog.Revision != expectedRevision) throw new InvalidOperationException("Профили изменились. Обновите список перед импортом.");
        ProfileBackupDocument document = archive.Document;
        // Идентификаторы и полномочия исходной установки никогда не переносятся.
        LaunchProfile profile = new()
        {
            Name = UniqueProfileName(document.Launch.Name, catalog.Profiles),
            Role = document.Launch.Role,
            Training = document.Launch.Training,
            HostsTrainingRoom = document.Launch.HostsTrainingRoom,
            MonitorOnly = document.Launch.MonitorOnly,
            Port = port,
            ServerUrl = document.Launch.ServerUrl,
            RoomUrl = document.Launch.RoomUrl,
            AccessMode = document.Launch.Role == LaunchRole.Client || document.Launch.Training && !document.Launch.HostsTrainingRoom
                ? document.Launch.AccessMode : LaunchAccessMode.TrustedNetwork,
            RustDeskCompatibilityRelay = document.Launch.RustDeskCompatibilityRelay,
            AllowNetwork = false
        };
        LaunchProfileStore.Validate(profile);
        string serverId = Guid.NewGuid().ToString("N");
        string staging = Path.Combine(_root, ".profile-import-" + profile.Id);
        string finalStation = Path.Combine(_root, profile.Training ? "training" : "stations", profile.Id);
        string finalClient = Path.Combine(_root, "clients", profile.Id);
        List<string> publishedPreferences = [];
        bool stationMoved = false, clientMoved = false, committed = false;
        try
        {
            string stagedStation = Path.Combine(staging, "station");
            string stagedClient = Path.Combine(staging, "client");
            Directory.CreateDirectory(Path.Combine(stagedClient, "settings"));
            if (document.Language is not null) await WriteJsonAsync(Path.Combine(stagedClient, "settings", "language.json"), document.Language, cancellationToken).ConfigureAwait(false);
            if (document.CwStyle is not null) await WriteJsonAsync(Path.Combine(stagedClient, "settings", "cw-style.json"), document.CwStyle, cancellationToken).ConfigureAwait(false);
            if (profile.Role != LaunchRole.Client)
            {
                Directory.CreateDirectory(Path.Combine(stagedStation, "settings"));
                await WriteBytesAsync(Path.Combine(stagedStation, "settings", "server-id.txt"), Encoding.UTF8.GetBytes(serverId), cancellationToken).ConfigureAwait(false);
                List<StationEntry> stations = [];
                foreach (ProfileBackupStation station in document.Stations)
                {
                    string id = "station-" + Guid.NewGuid().ToString("N")[..12];
                    stations.Add(new(id, station.Name, station.RadioModelId, station.Operator, PortableHardware(station.Hardware)));
                    if (station.Adif is not null) await WriteBytesAsync(Path.Combine(stagedStation, "logbook", $"cwcopilot-{id}.adi"), Encoding.UTF8.GetBytes(station.Adif), cancellationToken).ConfigureAwait(false);
                    if (station.Automation is not null) await WriteJsonAsync(Path.Combine(stagedStation, "settings", "imported-automation", id + ".json"), station.Automation, cancellationToken).ConfigureAwait(false);
                    if (station.Preferences is not null)
                    {
                        string name = $"operating-{BuildPreferenceKey($"{serverId}|{id}")}.json";
                        await WriteJsonAsync(Path.Combine(staging, "preferences", name), station.Preferences, cancellationToken).ConfigureAwait(false);
                    }
                }
                if (stations.Count > 0) await WriteJsonAsync(Path.Combine(stagedStation, "settings", "station-profiles.json"),
                    new StationCatalog(1, stations[document.ActiveStation].Id, stations.ToArray()), cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            // Сначала готовы все файлы. Только последняя атомарная запись каталога делает профиль доступным приложению.
            if (Directory.Exists(stagedStation))
            {
                EnsureNoLinks(finalStation);
                Directory.CreateDirectory(Path.GetDirectoryName(finalStation)!);
                Directory.Move(stagedStation, finalStation); stationMoved = true;
            }
            EnsureNoLinks(finalClient);
            Directory.CreateDirectory(Path.GetDirectoryName(finalClient)!);
            Directory.Move(stagedClient, finalClient); clientMoved = true;
            if (Directory.Exists(Path.Combine(staging, "preferences")))
            {
                string preferences = Path.Combine(_root, "preferences");
                EnsureNoLinks(preferences); Directory.CreateDirectory(preferences);
                foreach (string source in Directory.EnumerateFiles(Path.Combine(staging, "preferences")))
                {
                    string destination = Path.Combine(preferences, Path.GetFileName(source));
                    File.Move(source, destination); publishedPreferences.Add(destination);
                }
            }
            catalogStore.Save(catalog with { Profiles = [.. catalog.Profiles, profile] });
            committed = true;
            return profile;
        }
        finally
        {
            if (!committed)
            {
                if (stationMoved) DeleteOwnedDirectory(finalStation);
                if (clientMoved) DeleteOwnedDirectory(finalClient);
                foreach (string file in publishedPreferences) File.Delete(file);
            }
            DeleteOwnedDirectory(staging);
        }
    }

    private static async Task<StationAutomationSettings?> ReadAutomationAsync(string directory, string stationId, CancellationToken token)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stationId)));
        string? text = await ReadTextOptionalAsync(Path.Combine(directory, "station-sessions", hash + ".json"), MaximumSettingsBytes, token).ConfigureAwait(false);
        if (text is null) return await ReadOptionalAsync<StationAutomationSettings>(Path.Combine(directory, "imported-automation", stationId + ".json"), token).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(text);
        if (!document.RootElement.TryGetProperty("version", out JsonElement version) || !version.TryGetInt32(out int schema) || schema != 1 ||
            !document.RootElement.TryGetProperty("snapshot", out JsonElement snapshot) ||
            !snapshot.TryGetProperty("stationProfileId", out JsonElement identity) || identity.GetString() != stationId) throw InvalidArchive();
        return document.RootElement.TryGetProperty("automation", out JsonElement settings) && settings.ValueKind != JsonValueKind.Null
            ? settings.Deserialize<StationAutomationSettings>(JsonOptions) : null;
    }

    private void Validate(ProfileBackupDocument document)
    {
        if (document.Version != 1 || document.Launch is null || document.Stations is null || document.Stations.Length > 32 ||
            document.ActiveStation < 0 || (document.Stations.Length == 0 ? document.ActiveStation != 0 : document.ActiveStation >= document.Stations.Length) ||
            document.Launch.Role == LaunchRole.Client && document.Stations.Length != 0) throw InvalidArchive();
        LaunchProfileStore.Validate(new()
        {
            Name = document.Launch.Name,
            Role = document.Launch.Role,
            Training = document.Launch.Training,
            HostsTrainingRoom = document.Launch.HostsTrainingRoom,
            ServerUrl = document.Launch.ServerUrl,
            RoomUrl = document.Launch.RoomUrl,
            AccessMode = document.Launch.AccessMode,
            RustDeskCompatibilityRelay = document.Launch.RustDeskCompatibilityRelay
        });
        if (document.Language is not null) _ = DesktopLanguageSettings.Validate(document.Language);
        if (document.CwStyle is { WordsPerMinute: < 6 or > 48 }) throw InvalidArchive();
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (ProfileBackupStation station in document.Stations)
        {
            if (station is null || string.IsNullOrWhiteSpace(station.Name) || station.Name.Length > 80 || station.Name.Any(char.IsControl) ||
                !names.Add(station.Name) || station.RadioModelId is not ("icom-ic7100" or "xiegu-x6100" or "training-radio") ||
                (document.Launch.Training != (station.RadioModelId == "training-radio")) || station.Hardware is null) throw InvalidArchive();
            if (station.Operator is { } op) _ = new OperatorProfile(op.Callsign, op.Name, op.Qth, op.Locator, op.Country, op.City);
            _ = PortableHardware(station.Hardware);
            if (station.ContactCount != (station.Adif is null ? 0 : AdifDocument.Parse(station.Adif).Records.Count)) throw InvalidArchive();
            if (station.Automation is not null) validateAutomation(station.Automation);
            if (station.Preferences is { } preferences)
            {
                if (preferences.Bands is null || preferences.Bands.Any(static item => item.Value is null)) throw InvalidArchive();
                _ = DesktopOperatingPreferencesStore.Validate(preferences);
            }
        }
    }

    private static Icom7100Settings PortableHardware(Icom7100Settings hardware)
    {
        string[] bands = TransmitBandPolicy.Normalize(hardware.AllowedTransmitBands);
        return hardware with
        {
            PortName = null,
            AudioInputIndex = null,
            AudioInputId = null,
            AudioInputDisplayName = null,
            CwAudioOutputId = null,
            CwAudioOutputDisplayName = null,
            StationCallsign = null,
            AllowedTransmitBands = bands,
            MaximumRfPowerLevelsByBand = TransmitPowerLimitPolicy.Normalize(bands, hardware.MaximumRfPowerLevelsByBand)
        };
    }

    private static void ValidateCatalog(StationCatalog catalog)
    {
        if (catalog.Version != 1 || catalog.Profiles is null || catalog.Profiles.Length is < 1 or > 32 ||
            catalog.Profiles.Any(static station => station is null) ||
            !catalog.Profiles.Any(station => station.Id == catalog.ActiveProfileId) ||
            catalog.Profiles.Select(static station => station.Id).Distinct(StringComparer.Ordinal).Count() != catalog.Profiles.Length) throw InvalidArchive();
        foreach (StationEntry station in catalog.Profiles)
            if (station.Id is null || station.Id.Length is < 1 or > 48 || station.Id.Any(static character => !char.IsAsciiLetterOrDigit(character) && character != '-' && character != '_')) throw InvalidArchive();
    }

    private static string BuildPreferenceKey(string identity) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("station|" + identity.Trim())))[..16].ToLowerInvariant();

    private static string UniqueProfileName(string name, LaunchProfile[] profiles)
    {
        string candidate = name;
        for (int suffix = 2; profiles.Any(profile => profile.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)); suffix++)
        {
            string ending = " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
            candidate = name[..Math.Min(name.Length, 80 - ending.Length)] + ending;
        }
        return candidate;
    }

    private static async Task<T?> ReadOptionalAsync<T>(string path, CancellationToken token) where T : class
    {
        string? text = await ReadTextOptionalAsync(path, MaximumSettingsBytes, token).ConfigureAwait(false);
        return text is null ? null : JsonSerializer.Deserialize<T>(text, JsonOptions) ?? throw InvalidArchive();
    }

    private static async Task<string?> ReadTextOptionalAsync(string path, int maximum, CancellationToken token)
    {
        EnsureNoLinks(path);
        if (!File.Exists(path)) return null;
        await using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (input.Length > maximum) throw InvalidArchive();
        return new UTF8Encoding(false, true).GetString(await ReadBoundedAsync(input, maximum, token).ConfigureAwait(false)).TrimStart('\uFEFF');
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream input, int maximum, CancellationToken token)
    {
        using MemoryStream buffer = new();
        byte[] block = new byte[16384];
        int count;
        while ((count = await input.ReadAsync(block, token).ConfigureAwait(false)) != 0)
        {
            if (buffer.Length + count > maximum) throw InvalidArchive();
            await buffer.WriteAsync(block.AsMemory(0, count), token).ConfigureAwait(false);
        }
        return buffer.ToArray();
    }

    private static Task WriteJsonAsync<T>(string path, T value, CancellationToken token) =>
        WriteBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(value, DiskOptions), token);
    private static async Task WriteBytesAsync(string path, byte[] bytes, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using FileStream output = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await output.WriteAsync(bytes, token).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
    }

    private static void EnsureNoLinks(string path)
    {
        string? current = Path.GetFullPath(path);
        while (current is not null)
        {
            if ((File.Exists(current) || Directory.Exists(current)) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Перенос через ссылку на файл или каталог не поддерживается.");
            current = Path.GetDirectoryName(current);
        }
    }

    private void DeleteOwnedDirectory(string path)
    {
        string full = Path.GetFullPath(path);
        if (!full.StartsWith(Path.TrimEndingDirectorySeparator(_root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Каталог импорта находится вне хранилища.");
        EnsureNoLinks(full);
        if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
    }

    private static InvalidDataException InvalidArchive() => new("Резервная копия повреждена, несовместима или превышает допустимый размер.");
    private sealed record StationCatalog(int Version, string ActiveProfileId, StationEntry[] Profiles);
    private sealed record StationEntry(string Id, string Name, string RadioModelId, ProfileBackupOperator? Operator, Icom7100Settings Hardware);
}
