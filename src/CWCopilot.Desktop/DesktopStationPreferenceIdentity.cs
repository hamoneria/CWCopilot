using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CWCopilot.Desktop;

internal static class DesktopStationPreferenceIdentity
{
    public static string BuildKey(string stationProfileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationProfileId);
        string identity = $"station|{stationProfileId.Trim()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))
            [..16]
            .ToLowerInvariant();
    }

    public static void TryMigrateLegacyEndpointPreferences(
        string settingsDirectory,
        string destinationPath,
        Action<string>? diagnosticLog = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        if (File.Exists(destinationPath) || !Directory.Exists(settingsDirectory))
        {
            return;
        }

        try
        {
            FileInfo? source = new DirectoryInfo(settingsDirectory)
                .EnumerateFiles("operating-*.json", SearchOption.TopDirectoryOnly)
                .Where(file => !string.Equals(
                    file.FullName,
                    Path.GetFullPath(destinationPath),
                    StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(static file => file.LastWriteTimeUtc)
                .FirstOrDefault();
            if (source is null)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
            File.Copy(source.FullName, destinationPath, overwrite: false);
            diagnosticLog?.Invoke(
                "Operating preferences were migrated to the stable station profile.");
        }
        catch (Exception exception) when (exception is IOException or
            UnauthorizedAccessException)
        {
            diagnosticLog?.Invoke(
                $"Legacy operating preferences were not migrated to the station profile: {exception.Message}");
        }
    }

    public static void TryMigratePreferences(
        string sourcePath,
        string destinationPath,
        Action<string>? diagnosticLog = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        if (!File.Exists(sourcePath) || File.Exists(destinationPath))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
            File.Copy(sourcePath, destinationPath, overwrite: false);
            diagnosticLog?.Invoke(
                "Operating preferences were migrated from the node to the active station.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            diagnosticLog?.Invoke(
                $"Station operating preferences were not migrated: {exception.Message}");
        }
    }
}
