using System.Text.Json;
using System.Text.Json.Serialization;

namespace CWCopilot.Storage.Settings;

public sealed class DesktopConnectionSettingsStore(string filePath)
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

    public async Task<DesktopConnectionSettings> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            return Validate(new DesktopConnectionSettings());
        }

        DesktopConnectionSettings? settings;
        await using (FileStream stream = new(
            _filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            settings = await JsonSerializer.DeserializeAsync<DesktopConnectionSettings>(
                    stream,
                    JsonOptions,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (settings is null)
        {
            throw new InvalidDataException(
                "Desktop connection settings are empty.");
        }
        bool migrateLegacySimulation = HasLegacySimulation(settings);
        DesktopConnectionSettings validated = Validate(settings);
        if (migrateLegacySimulation)
        {
            await SaveAsync(validated, cancellationToken).ConfigureAwait(false);
        }
        return validated;
    }

    public async Task SaveAsync(
        DesktopConnectionSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings = Validate(settings);
        string? directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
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
                        settings,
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

    public static DesktopConnectionSettings Validate(DesktopConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        DesktopStationProfile legacyProfile = new(
            settings.StationProfileId,
            settings.StationProfileName,
            settings.Mode,
            settings.AgentUrl,
            settings.RustDeskCompatibilityRelay,
            settings.CredentialId,
            settings.TrustedNetworkMode,
            settings.RequiresAgentReconfiguration);
        IReadOnlyList<DesktopStationProfile> sourceProfiles =
            settings.StationProfiles is { Count: > 0 }
                ? settings.StationProfiles
                : [legacyProfile];
        if (sourceProfiles.Count > 32)
        {
            throw new InvalidDataException("Too many station profiles.");
        }

        List<DesktopStationProfile> profiles = [];
        HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (DesktopStationProfile profile in sourceProfiles)
        {
            DesktopStationProfile normalized = ValidateProfile(profile);
            if (!ids.Add(normalized.Id))
            {
                throw new InvalidDataException("Station profile ids must be unique.");
            }
            if (!names.Add(normalized.Name))
            {
                throw new InvalidDataException("Station profile names must be unique.");
            }
            profiles.Add(normalized);
        }

        string selectedId = NormalizeProfileId(settings.StationProfileId);
        DesktopStationProfile selected = profiles.FirstOrDefault(profile =>
                profile.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase)) ??
            throw new InvalidDataException("Selected station profile does not exist.");

        return settings with
        {
            Mode = selected.Mode,
            AgentUrl = selected.AgentUrl,
            RustDeskCompatibilityRelay = selected.RustDeskCompatibilityRelay,
            CredentialId = selected.CredentialId,
            TrustedNetworkMode = selected.TrustedNetworkMode,
            StationProfileId = selected.Id,
            StationProfileName = selected.Name,
            StationProfiles = profiles,
            RequiresAgentReconfiguration = selected.RequiresAgentReconfiguration
        };
    }

    private static DesktopStationProfile ValidateProfile(DesktopStationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        string profileId = NormalizeProfileId(profile.Id);
        string profileName = profile.Name?.Trim() ?? string.Empty;
        if (profileName.Length is < 1 or > 64 || profileName.Any(char.IsControl))
        {
            throw new InvalidDataException("Station profile name is invalid.");
        }

        string agentUrl = profile.AgentUrl?.Trim() ?? string.Empty;
        bool legacySimulationLocal =
            profile.Mode == DesktopConnectionMode.SimulationLocal;
        bool legacySimulationRemote =
            profile.Mode == DesktopConnectionMode.SimulationRemote;
        bool legacySimulation = legacySimulationLocal || legacySimulationRemote;
        DesktopConnectionMode mode = legacySimulationLocal
            ? DesktopConnectionMode.Local
            : legacySimulationRemote
                ? DesktopConnectionMode.Remote
                : profile.Mode;

        if (!Uri.TryCreate(agentUrl, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttp ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidDataException(
                "Agent URL must be an HTTP origin without path, query or credentials.");
        }

        bool isRemote = mode == DesktopConnectionMode.Remote;
        if (!isRemote && !uri.IsLoopback)
        {
            throw new InvalidDataException("Local Desktop mode requires a loopback Agent URL.");
        }

        string? credentialId = string.IsNullOrWhiteSpace(profile.CredentialId)
            ? null
            : profile.CredentialId.Trim();
        if (credentialId is not null && !credentialId.All(static character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'))
        {
            throw new InvalidDataException("Desktop credential id is invalid.");
        }

        bool trustedNetworkMode = isRemote &&
            (legacySimulation || profile.TrustedNetworkMode);
        if (mode == DesktopConnectionMode.Remote &&
            !trustedNetworkMode && credentialId is null)
        {
            throw new InvalidDataException("Remote Desktop mode requires a credential reference.");
        }

        return profile with
        {
            Id = profileId,
            Name = profileName,
            Mode = mode,
            AgentUrl = uri.AbsoluteUri.TrimEnd('/'),
            RustDeskCompatibilityRelay =
                isRemote &&
                profile.RustDeskCompatibilityRelay,
            CredentialId = !isRemote || trustedNetworkMode ? null : credentialId,
            TrustedNetworkMode = trustedNetworkMode,
            RequiresAgentReconfiguration =
                profile.RequiresAgentReconfiguration || legacySimulation
        };
    }

    private static string NormalizeProfileId(string? value)
    {
        string profileId = value?.Trim() ?? string.Empty;
        if (profileId.Length is < 1 or > 64 ||
            !profileId.All(static character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            throw new InvalidDataException("Station profile id is invalid.");
        }
        return profileId;
    }

    private static bool HasLegacySimulation(DesktopConnectionSettings settings)
    {
        IEnumerable<DesktopStationProfile> profiles =
            settings.StationProfiles is { Count: > 0 }
                ? settings.StationProfiles
                :
                [
                    new DesktopStationProfile(
                        settings.StationProfileId,
                        settings.StationProfileName,
                        settings.Mode,
                        settings.AgentUrl)
                ];
        return profiles.Any(static profile =>
            profile.Mode is
                DesktopConnectionMode.SimulationLocal or
                DesktopConnectionMode.SimulationRemote);
    }
}
