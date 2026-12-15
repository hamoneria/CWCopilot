namespace CWCopilot.Storage.Settings;

public sealed record CWCopilotDataPaths(
    string MachineRoot,
    string UserRoot,
    bool IsPortable)
{
    public const string InstalledMarkerFileName = ".cwcopilot-installed";

    public string MachineSettingsDirectory => Path.Combine(MachineRoot, "settings");

    public string MachineDiagnosticsDirectory => Path.Combine(MachineRoot, "diagnostics");

    public string MachineLogbookDirectory => Path.Combine(MachineRoot, "logbook");

    public string UserSettingsDirectory => Path.Combine(UserRoot, "settings");

    public string UserDiagnosticsDirectory => Path.Combine(UserRoot, "diagnostics");

    public string UserSimulationsDirectory => Path.Combine(UserRoot, "simulations");

    public static CWCopilotDataPaths Resolve(string productBaseDirectory) =>
        Resolve(
            productBaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static CWCopilotDataPaths Resolve(
        string productBaseDirectory,
        string commonApplicationData,
        string localApplicationData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productBaseDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(commonApplicationData);
        ArgumentException.ThrowIfNullOrWhiteSpace(localApplicationData);

        string baseDirectory = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(productBaseDirectory));
        bool installed = File.Exists(Path.Combine(baseDirectory, InstalledMarkerFileName)) ||
            (Directory.GetParent(baseDirectory) is { } parent &&
             File.Exists(Path.Combine(parent.FullName, InstalledMarkerFileName)));
        if (!installed)
        {
            string portableRoot = Path.Combine(baseDirectory, "local");
            return new CWCopilotDataPaths(portableRoot, portableRoot, IsPortable: true);
        }

        return new CWCopilotDataPaths(
            Path.Combine(Path.GetFullPath(commonApplicationData), "CWCopilot", "Agent"),
            Path.Combine(Path.GetFullPath(localApplicationData), "CWCopilot", "Desktop"),
            IsPortable: false);
    }
}
