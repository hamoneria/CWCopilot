using System.Text.Json;
using System.Text.Json.Serialization;

namespace CWCopilot.Storage.Settings;

public enum LaunchRole { Local, Server, Client }
public enum LaunchAccessMode { Token, Password, TrustedNetwork }

public sealed record LaunchProfile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "Станция";
    public LaunchRole Role { get; init; }
    public bool Training { get; init; }
    public bool HostsTrainingRoom { get; init; }
    public bool AllowNetwork { get; init; }
    public bool ServerAlerts { get; init; }
    public bool AutomaticReceive { get; init; }
    public bool MonitorOnly { get; init; }
    public int Port { get; init; } = 7310;
    public string ServerUrl { get; init; } = "http://127.0.0.1:7310";
    public string? RoomUrl { get; init; }
    public string? RoomCredentialId { get; init; }
    public LaunchAccessMode AccessMode { get; init; }
    public string? LocalCredentialId { get; init; }
    public string? MonitorCredentialId { get; init; }
    public string? NetworkAddress { get; init; }
    public bool NetworkMonitorOnly { get; init; }
    public bool? RustDeskCompatibilityRelay { get; init; }
    public string? BrowserHostName { get; init; }
}

public sealed record LaunchProfileCatalog(int Version, long Revision, string? SelectedId, LaunchProfile[] Profiles);

public sealed class LaunchProfileStore(string directory)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    public LaunchProfileCatalog Load()
    {
        string path = Path.Combine(DirectoryPath, "launch-profiles.json");
        if (!File.Exists(path)) return new(1, 0, null, []);
        LaunchProfileCatalog catalog;
        try
        {
            catalog = JsonSerializer.Deserialize<LaunchProfileCatalog>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException("Каталог профилей запуска пуст.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Не удалось прочитать каталог профилей запуска. Сохранённые настройки не изменены.", exception);
        }
        if (catalog.Version != 1 || catalog.Revision < 0 || catalog.Profiles is null || catalog.Profiles.Length > 64 ||
            catalog.Profiles.Any(p => p is null) ||
            catalog.Profiles.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != catalog.Profiles.Length)
            throw new InvalidDataException("Неизвестная версия или повреждённый каталог профилей запуска.");
        foreach (LaunchProfile profile in catalog.Profiles) Validate(profile);
        return catalog with
        {
            Profiles = catalog.Profiles.Select(ImportLegacyRustDeskChoice)
            .Select(MigrateLocalBrowserAccess).ToArray()
        };
    }

    private LaunchProfile ImportLegacyRustDeskChoice(LaunchProfile profile)
    {
        if (profile.Role != LaunchRole.Client || profile.RustDeskCompatibilityRelay.HasValue) return profile;
        string root = Path.GetDirectoryName(DirectoryPath)!;
        string path = Path.Combine(root, "clients", profile.Id, "settings", "desktop-connection.json");
        if (!File.Exists(path)) return profile;
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement settings = document.RootElement;
            if (settings.ValueKind == JsonValueKind.Object && settings.EnumerateObject().Any(property =>
                property.Name.Equals(nameof(LaunchProfile.RustDeskCompatibilityRelay), StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind == JsonValueKind.True))
                return profile with { RustDeskCompatibilityRelay = true };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) { }
        return profile;
    }

    public LaunchProfileCatalog Save(LaunchProfileCatalog catalog)
    {
        Directory.CreateDirectory(DirectoryPath);
        using FileStream guard = new(Path.Combine(DirectoryPath, "launch-profiles.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        LaunchProfileCatalog current = Load();
        if (current.Revision != catalog.Revision)
            throw new InvalidOperationException("Профили изменены в другом окне. Откройте настройки повторно.");
        foreach (LaunchProfile profile in catalog.Profiles) Validate(profile);
        if (catalog.Profiles.Length > 64 || catalog.Profiles.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != catalog.Profiles.Length ||
            (catalog.SelectedId is not null && !catalog.Profiles.Any(p => p.Id == catalog.SelectedId)))
            throw new InvalidDataException("Некорректный список профилей запуска.");
        LaunchProfileCatalog saved = catalog with { Version = 1, Revision = current.Revision + 1 };
        string path = Path.Combine(DirectoryPath, "launch-profiles.json");
        string temp = path + ".tmp";
        try
        {
            using (FileStream file = new(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, saved, JsonOptions);
                file.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return saved;
    }

    public static void Validate(LaunchProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _ = NormalizeBrowserHostName(profile.BrowserHostName);
        if (!Guid.TryParseExact(profile.Id, "N", out _) || string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 80 ||
            profile.Port is < 1024 or > 65535 || !Enum.IsDefined(profile.Role))
            throw new InvalidDataException("Проверьте имя, роль и порт профиля запуска.");
        _ = ValidateOrigin(profile.ServerUrl);
        if (profile.Role == LaunchRole.Client && profile.RustDeskCompatibilityRelay is true &&
            ValidateOrigin(profile.ServerUrl).Scheme != Uri.UriSchemeHttp)
            throw new InvalidDataException("Для TCP-туннеля RustDesk укажите адрес http://localhost с локальным портом туннеля.");
        if (profile.Training && profile.Role != LaunchRole.Client && !profile.HostsTrainingRoom &&
            profile.RustDeskCompatibilityRelay is true && ValidateOrigin(profile.RoomUrl ?? "").Scheme != Uri.UriSchemeHttp)
            throw new InvalidDataException("Для учебного эфира через TCP-туннель RustDesk укажите HTTP-адрес комнаты с локальным портом туннеля.");
        if (!Enum.IsDefined(profile.AccessMode)) throw new InvalidDataException("Неизвестный способ подключения.");
        if (profile.AllowNetwork && profile.Role != LaunchRole.Client &&
            profile.NetworkAddress is not null &&
            (!System.Net.IPAddress.TryParse(profile.NetworkAddress, out var address) ||
             address.AddressFamily is not (System.Net.Sockets.AddressFamily.InterNetwork or System.Net.Sockets.AddressFamily.InterNetworkV6) ||
             System.Net.IPAddress.IsLoopback(address) || address.Equals(System.Net.IPAddress.Any) || address.Equals(System.Net.IPAddress.IPv6Any) ||
             address.Equals(System.Net.IPAddress.Broadcast)))
            throw new InvalidDataException("Выберите конкретный сетевой интерфейс для подключения, например VPN.");
        if (profile.Training && profile.Role != LaunchRole.Client && !profile.HostsTrainingRoom) _ = ValidateOrigin(profile.RoomUrl ?? "");
        if (!profile.Training && profile.HostsTrainingRoom)
            throw new InvalidDataException("Учебный эфир доступен только учебной станции.");
    }

    public static Uri ValidateOrigin(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https") || uri.AbsolutePath != "/" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("Введите адрес сервера без пути, параметров и пароля.");
        return uri;
    }

    internal static LaunchProfile MigrateLocalBrowserAccess(LaunchProfile profile) =>
        profile.Role != LaunchRole.Client && !profile.AllowNetwork && profile.AccessMode == LaunchAccessMode.Password &&
        profile.RoomCredentialId is null && profile.MonitorCredentialId is null
            ? profile with { AccessMode = LaunchAccessMode.TrustedNetwork } : profile;

    public static string? NormalizeBrowserHostName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string name = value.Trim().ToLowerInvariant();
        if (name.Length > 253 || name.Split('.').Any(static part => part.Length is < 1 or > 63 ||
                !char.IsAsciiLetterOrDigit(part[0]) || !char.IsAsciiLetterOrDigit(part[^1]) ||
                part.Any(static c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
            throw new InvalidDataException("Введите только имя панели без протокола, порта, пути и символа *.");
        return name;
    }
}
