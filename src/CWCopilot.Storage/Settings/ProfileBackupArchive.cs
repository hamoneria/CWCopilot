using CWCopilot.Contracts;

namespace CWCopilot.Storage.Settings;

/// <summary>Проверенная копия профиля; предпросмотр и импорт используют одни и те же данные.</summary>
public sealed class ProfileBackupArchive
{
    internal ProfileBackupArchive(ProfileBackupDocument document) => Document = document;
    internal ProfileBackupDocument Document { get; }
    public string Name => Document.Launch.Name;
    public LaunchRole Role => Document.Launch.Role;
    public bool Training => Document.Launch.Training;
    public string? ServerUrl => Role == LaunchRole.Client ? Document.Launch.ServerUrl : null;
    public DateTimeOffset CreatedAtUtc => Document.CreatedAtUtc;
    public int StationCount => Document.Stations.Length;
    public int ContactCount => Document.Stations.Sum(static station => station.ContactCount);
    public bool HasAutomation => Document.Stations.Any(static station => station.Automation is not null);
    public bool HasPreferences => Document.Language is not null || Document.CwStyle is not null ||
        Document.Stations.Any(static station => station.Preferences is not null);
}

internal sealed record ProfileBackupLaunch(string Name, LaunchRole Role, bool Training, bool HostsTrainingRoom,
    bool MonitorOnly, string ServerUrl, string? RoomUrl, LaunchAccessMode AccessMode, bool RustDeskCompatibilityRelay);
internal sealed record ProfileBackupOperator(string Callsign, string? Name, string? Qth, string? Locator,
    string? Country, string? City);
internal sealed record ProfileBackupStation(string Name, string RadioModelId, ProfileBackupOperator? Operator,
    Icom7100Settings Hardware, string? Adif, int ContactCount, StationAutomationSettings? Automation,
    DesktopOperatingPreferences? Preferences);
internal sealed record ProfileBackupDocument(int Version, DateTimeOffset CreatedAtUtc, ProfileBackupLaunch Launch,
    int ActiveStation, ProfileBackupStation[] Stations, DesktopLanguageSettings? Language,
    DesktopCwStylePreferences? CwStyle);
