namespace CWCopilot.Storage.Settings;

public static class StationDataImporter
{
    public static bool HasStation(string root) => File.Exists(Path.Combine(root, "settings", "station-profiles.json")) ||
        File.Exists(Path.Combine(root, "settings", "ic7100.json"));

    public static void Import(string sourceRoot, string destinationRoot)
    {
        string source = Path.GetFullPath(sourceRoot);
        string destination = Path.GetFullPath(destinationRoot);
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase) || !HasStation(source) || Directory.Exists(destination))
            throw new InvalidOperationException("Импорт возможен только из существующей станции в новый пустой профиль.");
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Импорт через ссылку на каталог не поддерживается.");
        string staging = destination + ".import-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.Combine(staging, "settings"));
        try
        {
            foreach (string name in new[] { "station-profiles.json", "ic7100.json", "operator.json", "server-id.txt" })
                CopyIfPresent(Path.Combine(source, "settings", name), Path.Combine(staging, "settings", name));
            string logs = Path.Combine(source, "logbook");
            if (Directory.Exists(logs) && !File.GetAttributes(logs).HasFlag(FileAttributes.ReparsePoint))
                foreach (string file in Directory.EnumerateFiles(logs, "*.adi", SearchOption.TopDirectoryOnly))
                    CopyIfPresent(file, Path.Combine(staging, "logbook", Path.GetFileName(file)));
            Directory.Move(staging, destination);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    private static void CopyIfPresent(string source, string destination)
    {
        if (!File.Exists(source)) return;
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(Path.GetDirectoryName(source)!).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Импорт через ссылку на файл не поддерживается.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination, overwrite: false);
    }
}
