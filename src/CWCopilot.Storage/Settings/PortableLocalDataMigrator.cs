namespace CWCopilot.Storage.Settings;

public static class PortableLocalDataMigrator
{
    private static readonly string[] LegacyDirectoryNames =
    [
        "CWCopilot-Desktop-win-x64",
        "CWCopilot-Diagnostics-win-x64"
    ];

    private static readonly string[] PrivateDataDirectories = ["settings", "logbook"];

    public static int TryMigrate(string productBaseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productBaseDirectory);
        string targetBase = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(productBaseDirectory));
        string? parent = Directory.GetParent(targetBase)?.FullName;
        if (parent is null)
        {
            return 0;
        }

        int copiedFiles = 0;
        foreach (string legacyName in LegacyDirectoryNames)
        {
            string sourceBase = Path.GetFullPath(Path.Combine(parent, legacyName));
            if (sourceBase.Equals(targetBase, StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(sourceBase) ||
                IsReparsePoint(sourceBase))
            {
                continue;
            }

            foreach (string dataDirectory in PrivateDataDirectories)
            {
                string source = Path.Combine(sourceBase, "local", dataDirectory);
                string target = Path.Combine(targetBase, "local", dataDirectory);
                copiedFiles += CopyMissingFiles(source, target);
            }
        }

        return copiedFiles;
    }

    private static int CopyMissingFiles(string sourceDirectory, string targetDirectory)
    {
        if (!Directory.Exists(sourceDirectory) || IsReparsePoint(sourceDirectory))
        {
            return 0;
        }

        int copiedFiles = 0;
        foreach (string sourceFile in Directory.EnumerateFiles(
                     sourceDirectory,
                     "*",
                     SearchOption.TopDirectoryOnly))
        {
            if (File.GetAttributes(sourceFile).HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            Directory.CreateDirectory(targetDirectory);
            string targetFile = Path.Combine(targetDirectory, Path.GetFileName(sourceFile));
            if (!File.Exists(targetFile))
            {
                File.Copy(sourceFile, targetFile, overwrite: false);
                copiedFiles++;
            }
        }

        foreach (string sourceChild in Directory.EnumerateDirectories(sourceDirectory))
        {
            if (IsReparsePoint(sourceChild))
            {
                continue;
            }

            string targetChild = Path.Combine(targetDirectory, Path.GetFileName(sourceChild));
            copiedFiles += CopyMissingFiles(sourceChild, targetChild);
        }

        return copiedFiles;
    }

    private static bool IsReparsePoint(string path) =>
        File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
}
