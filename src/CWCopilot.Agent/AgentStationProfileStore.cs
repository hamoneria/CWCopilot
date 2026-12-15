using System.Text.Json;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Radio;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Agent;

public sealed record ActiveAgentStationProfile(
    string Id,
    string Name,
    string RadioModelId,
    string RadioModelName,
    OperatorProfile? Operator,
    Icom7100Settings Hardware)
{
    public bool RequiresCwAudioOutput => RadioModelId == AgentStationProfileStore.XieguX6100ModelId &&
        string.IsNullOrWhiteSpace(Hardware.CwAudioOutputId);
}

public sealed class AgentStationProfileStore(
    string filePath,
    string legacyHardwarePath,
    string legacyOperatorPath) : IDisposable
{
    public const string Icom7100ModelId = "icom-ic7100";
    public const string XieguX6100ModelId = "xiegu-x6100";
    public const string TrainingModelId = "training-radio";
    public const int MaximumProfiles = 32;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _filePath = ValidatePath(filePath);
    private readonly string _legacyOperatorPath = ValidatePath(legacyOperatorPath);
    private readonly Icom7100SettingsStore _legacyHardwareStore = new(legacyHardwarePath);
    private readonly OperatorProfileStore _legacyOperatorStore = new(legacyOperatorPath);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private StationProfilesDocument? _document;

    public async Task<ActiveAgentStationProfile> GetActiveAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StationProfilesDocument document = await LoadCoreAsync(cancellationToken)
                .ConfigureAwait(false);
            return ToActive(GetActive(document));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStationProfilesResponse> GetProfilesAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StationProfilesDocument document = await LoadCoreAsync(cancellationToken)
                .ConfigureAwait(false);
            return ToResponse(document);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStationProfilesResponse> CreateAsync(
        string name,
        string radioModelId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StationProfilesDocument current = await LoadCoreAsync(cancellationToken)
                .ConfigureAwait(false);
            if (current.Profiles.Length >= MaximumProfiles)
            {
                throw new InvalidOperationException(
                    $"No more than {MaximumProfiles} station profiles are allowed.");
            }

            name = ValidateName(name, current.Profiles, exceptId: null);
            radioModelId = NormalizeRadioModelId(radioModelId);
            string id = $"station-{Guid.NewGuid():N}"[..20];
            StoredStationProfile created = new(
                id,
                name,
                radioModelId,
                Operator: null,
                Hardware: new Icom7100Settings());
            StationProfilesDocument updated = current with
            {
                Profiles = [.. current.Profiles, created]
            };
            await SaveCoreAsync(updated, mirrorActive: false, cancellationToken)
                .ConfigureAwait(false);
            return ToResponse(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStationProfilesResponse> UpdateIdentityAsync(
        string profileId,
        string name,
        string radioModelId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StationProfilesDocument current = await LoadCoreAsync(cancellationToken)
                .ConfigureAwait(false);
            StoredStationProfile profile = Find(current, profileId);
            name = ValidateName(name, current.Profiles, profile.Id);
            radioModelId = NormalizeRadioModelId(radioModelId);
            StoredStationProfile replacement = profile with
            {
                Name = name,
                RadioModelId = radioModelId
            };
            StationProfilesDocument updated = Replace(current, replacement);
            await SaveCoreAsync(
                    updated,
                    mirrorActive: profile.Id.Equals(current.ActiveProfileId, StringComparison.OrdinalIgnoreCase),
                    cancellationToken)
                .ConfigureAwait(false);
            return ToResponse(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStationProfilesResponse> ActivateAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StationProfilesDocument current = await LoadCoreAsync(cancellationToken)
                .ConfigureAwait(false);
            StoredStationProfile profile = Find(current, profileId);
            StationProfilesDocument updated = current with { ActiveProfileId = profile.Id };
            await SaveCoreAsync(updated, mirrorActive: true, cancellationToken)
                .ConfigureAwait(false);
            return ToResponse(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStationProfilesResponse> DeleteAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StationProfilesDocument current = await LoadCoreAsync(cancellationToken)
                .ConfigureAwait(false);
            StoredStationProfile profile = Find(current, profileId);
            if (current.Profiles.Length == 1)
            {
                throw new InvalidOperationException(
                    "The only station profile cannot be deleted.");
            }
            if (profile.Id.Equals(current.ActiveProfileId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Activate another station profile first.");
            }

            StationProfilesDocument updated = current with
            {
                Profiles = current.Profiles
                    .Where(item => !item.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase))
                    .ToArray()
            };
            await SaveCoreAsync(updated, mirrorActive: false, cancellationToken)
                .ConfigureAwait(false);
            return ToResponse(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStationProfilesResponse> ApplyCatalogAsync(
        ApplyAgentStationProfilesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StationProfilesDocument current = await LoadCoreAsync(cancellationToken)
                .ConfigureAwait(false);
            if (request.Profiles is null || request.Profiles.Count is < 1 or > MaximumProfiles)
            {
                throw new InvalidDataException(
                    "Between 1 and 32 station profiles must remain.");
            }

            List<StoredStationProfile> profiles = [];
            foreach (AgentStationProfileDefinition definition in request.Profiles)
            {
                string id = ValidateId(definition.Id);
                string name = ValidateName(definition.Name, profiles, exceptId: null);
                string modelId = NormalizeRadioModelId(definition.RadioModelId);
                StoredStationProfile? existing = current.Profiles.FirstOrDefault(profile =>
                    profile.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                profiles.Add(existing is null
                    ? new StoredStationProfile(
                        id,
                        name,
                        modelId,
                        Operator: null,
                        Hardware: new Icom7100Settings())
                    : existing with { Name = name, RadioModelId = modelId });
            }

            if (profiles.Select(static profile => profile.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != profiles.Count)
            {
                throw new InvalidDataException(
                    "Station profile identifiers must be unique.");
            }

            string activeId = ValidateId(request.ActiveProfileId);
            if (!profiles.Any(profile => profile.Id.Equals(activeId, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException(
                    "The selected active station profile was not found.");
            }

            StationProfilesDocument updated = new(1, activeId, profiles.ToArray());
            await SaveCoreAsync(updated, mirrorActive: true, cancellationToken)
                .ConfigureAwait(false);
            return ToResponse(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ActiveAgentStationProfile> UpdateHardwareAsync(
        Func<Icom7100Settings, Icom7100Settings> update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StationProfilesDocument current = await LoadCoreAsync(cancellationToken)
                .ConfigureAwait(false);
            StoredStationProfile profile = GetActive(current);
            Icom7100Settings hardware = NormalizeHardware(update(profile.Hardware));
            StationProfilesDocument updated = Replace(current, profile with { Hardware = hardware });
            await SaveCoreAsync(updated, mirrorActive: true, cancellationToken)
                .ConfigureAwait(false);
            return ToActive(GetActive(updated));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ActiveAgentStationProfile> UpdateOperatorAsync(
        OperatorProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StationProfilesDocument current = await LoadCoreAsync(cancellationToken)
                .ConfigureAwait(false);
            StoredStationProfile active = GetActive(current);
            StoredOperator stored = new(
                profile.Callsign,
                profile.Name,
                profile.Qth,
                profile.Locator,
                profile.Country,
                profile.City);
            Icom7100Settings hardware = active.Hardware with
            {
                StationCallsign = profile.Callsign
            };
            StationProfilesDocument updated = Replace(
                current,
                active with { Operator = stored, Hardware = hardware });
            await SaveCoreAsync(updated, mirrorActive: true, cancellationToken)
                .ConfigureAwait(false);
            return ToActive(GetActive(updated));
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StationProfilesDocument> LoadCoreAsync(CancellationToken cancellationToken)
    {
        if (_document is not null)
        {
            return _document;
        }

        if (File.Exists(_filePath))
        {
            await using FileStream stream = new(
                _filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            StationProfilesDocument? loaded = await JsonSerializer.DeserializeAsync<StationProfilesDocument>(
                    stream,
                    JsonOptions,
                    cancellationToken)
                .ConfigureAwait(false);
            _document = ValidateDocument(loaded ?? throw new InvalidDataException(
                "The station profile file is empty."));
            return _document;
        }

        Icom7100Settings hardware = await _legacyHardwareStore.LoadAsync(cancellationToken)
            .ConfigureAwait(false) ?? new Icom7100Settings();
        OperatorProfile? operatorProfile = await _legacyOperatorStore.LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        StoredOperator? storedOperator = operatorProfile is null
            ? null
            : new StoredOperator(
                operatorProfile.Callsign,
                operatorProfile.Name,
                operatorProfile.Qth,
                operatorProfile.Locator,
                operatorProfile.Country,
                operatorProfile.City);
        _document = new StationProfilesDocument(
            Version: 1,
            ActiveProfileId: "default",
            Profiles:
            [
                new StoredStationProfile(
                    "default",
                    "Primary station",
                    Icom7100ModelId,
                    storedOperator,
                    NormalizeHardware(hardware))
            ]);
        await SaveCoreAsync(_document, mirrorActive: true, cancellationToken)
            .ConfigureAwait(false);
        return _document;
    }

    private async Task SaveCoreAsync(
        StationProfilesDocument document,
        bool mirrorActive,
        CancellationToken cancellationToken)
    {
        document = ValidateDocument(document);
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
                await JsonSerializer.SerializeAsync(stream, document, JsonOptions, cancellationToken)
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

        _document = document;
        if (mirrorActive)
        {
            StoredStationProfile active = GetActive(document);
            await _legacyHardwareStore.SaveAsync(active.Hardware, cancellationToken)
                .ConfigureAwait(false);
            if (active.Operator is null)
            {
                if (File.Exists(_legacyOperatorPath))
                {
                    File.Delete(_legacyOperatorPath);
                }
            }
            else
            {
                await _legacyOperatorStore.SaveAsync(ToOperator(active.Operator), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private static StationProfilesDocument ValidateDocument(StationProfilesDocument document)
    {
        if (document.Profiles is null || document.Profiles.Length is < 1 or > MaximumProfiles)
        {
            throw new InvalidDataException(
                "The file must contain between 1 and 32 station profiles.");
        }

        List<StoredStationProfile> normalized = [];
        foreach (StoredStationProfile profile in document.Profiles)
        {
            string id = ValidateId(profile.Id);
            string name = ValidateName(profile.Name, normalized, exceptId: null);
            normalized.Add(profile with
            {
                Id = id,
                Name = name,
                RadioModelId = NormalizeRadioModelId(profile.RadioModelId),
                Hardware = NormalizeHardware(profile.Hardware ?? new Icom7100Settings())
            });
        }

        if (normalized.Select(static profile => profile.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Count)
        {
            throw new InvalidDataException(
                "Station profile identifiers must be unique.");
        }

        string activeId = ValidateId(document.ActiveProfileId);
        if (!normalized.Any(profile => profile.Id.Equals(activeId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException(
                "The active station profile was not found.");
        }

        return new StationProfilesDocument(1, activeId, normalized.ToArray());
    }

    private static string ValidateId(string value)
    {
        string id = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (id.Length is < 1 or > 48 || id.Any(character =>
                !(character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
        {
            throw new InvalidDataException(
                "The station profile identifier is invalid.");
        }
        return id;
    }

    private static string ValidateName(
        string value,
        IReadOnlyCollection<StoredStationProfile> profiles,
        string? exceptId)
    {
        string name = value?.Trim() ?? string.Empty;
        if (name.Length is < 1 or > 80 || name.Any(char.IsControl))
        {
            throw new InvalidDataException(
                "The station name must contain between 1 and 80 characters.");
        }
        if (profiles.Any(profile =>
                !profile.Id.Equals(exceptId, StringComparison.OrdinalIgnoreCase) &&
                profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException(
                "Station profile names must be unique.");
        }
        return name;
    }

    public static string NormalizeRadioModelId(string value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            Icom7100ModelId => Icom7100ModelId,
            XieguX6100ModelId => XieguX6100ModelId,
            TrainingModelId => TrainingModelId,
            _ => throw new InvalidDataException("The selected radio model is unsupported.")
        };

    public static string GetRadioModelName(string radioModelId) =>
        NormalizeRadioModelId(radioModelId) switch
        {
            Icom7100ModelId => "Icom IC-7100",
            XieguX6100ModelId => "Xiegu X6100",
            TrainingModelId => "Учебный трансивер",
            _ => throw new InvalidDataException("The selected radio model is unsupported.")
        };

    private static Icom7100Settings NormalizeHardware(Icom7100Settings hardware)
    {
        string[] bands = TransmitBandPolicy.Normalize(hardware.AllowedTransmitBands);
        return hardware with
        {
            AllowedTransmitBands = bands,
            MaximumRfPowerLevelsByBand = TransmitPowerLimitPolicy.Normalize(
                bands,
                hardware.MaximumRfPowerLevelsByBand)
        };
    }

    private static StationProfilesDocument Replace(
        StationProfilesDocument document,
        StoredStationProfile replacement) => document with
        {
            Profiles = document.Profiles
                .Select(profile => profile.Id.Equals(replacement.Id, StringComparison.OrdinalIgnoreCase)
                    ? replacement
                    : profile)
                .ToArray()
        };

    private static StoredStationProfile Find(StationProfilesDocument document, string profileId)
    {
        string id = ValidateId(profileId);
        return document.Profiles.FirstOrDefault(profile =>
                profile.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ??
            throw new KeyNotFoundException("The station profile was not found.");
    }

    private static StoredStationProfile GetActive(StationProfilesDocument document) =>
        Find(document, document.ActiveProfileId);

    private static ActiveAgentStationProfile ToActive(StoredStationProfile profile) => new(
        profile.Id,
        profile.Name,
        profile.RadioModelId,
        GetRadioModelName(profile.RadioModelId),
        profile.Operator is null ? null : ToOperator(profile.Operator),
        profile.Hardware);

    private static OperatorProfile ToOperator(StoredOperator profile) => new(
        profile.Callsign,
        profile.Name,
        profile.Qth,
        profile.Locator,
        profile.Country,
        profile.City);

    private static AgentStationProfilesResponse ToResponse(StationProfilesDocument document) =>
        new(
            document.ActiveProfileId,
            document.Profiles.Select(profile => new AgentStationProfileSummary(
                profile.Id,
                profile.Name,
                profile.RadioModelId,
                GetRadioModelName(profile.RadioModelId),
                profile.Id.Equals(document.ActiveProfileId, StringComparison.OrdinalIgnoreCase),
                profile.Operator?.Callsign,
                !string.IsNullOrWhiteSpace(profile.Hardware.PortName) &&
                    (!string.IsNullOrWhiteSpace(profile.Hardware.AudioInputId) ||
                     profile.Hardware.AudioInputIndex is not null)))
                .ToArray());

    private static string ValidatePath(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return Path.GetFullPath(value);
    }

    public void Dispose()
    {
        _gate.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed record StationProfilesDocument(
        int Version,
        string ActiveProfileId,
        StoredStationProfile[] Profiles);

    private sealed record StoredStationProfile(
        string Id,
        string Name,
        string RadioModelId,
        StoredOperator? Operator,
        Icom7100Settings Hardware);

    private sealed record StoredOperator(
        string Callsign,
        string? Name,
        string? Qth,
        string? Locator,
        string? Country,
        string? City);
}
