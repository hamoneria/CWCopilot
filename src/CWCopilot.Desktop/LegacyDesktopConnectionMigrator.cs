using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

internal static class LegacyDesktopConnectionMigrator
{
    private static readonly string[] LegacyProductDirectoryNames =
    [
        "CWCopilot-Desktop-win-x64",
        "CWCopilot-Diagnostics-win-x64"
    ];

    public static async Task<bool> TryMigrateAsync(
        string baseDirectory,
        string destinationSettingsPath,
        ISecretStore credentialStore,
        Func<string, string>? decryptToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationSettingsPath);
        ArgumentNullException.ThrowIfNull(credentialStore);
        if (File.Exists(destinationSettingsPath))
        {
            return false;
        }

        try
        {
            foreach (string settingsDirectory in EnumerateSettingsDirectories(baseDirectory))
            {
                string nativeSettingsPath = Path.Combine(
                    settingsDirectory,
                    "desktop-connection.json");
                if (!Path.GetFullPath(nativeSettingsPath).Equals(
                        Path.GetFullPath(destinationSettingsPath),
                        StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(nativeSettingsPath))
                {
                    DesktopConnectionSettings native = await new DesktopConnectionSettingsStore(
                            nativeSettingsPath)
                        .LoadAsync(cancellationToken)
                        .ConfigureAwait(false);
                    if (native.Mode == DesktopConnectionMode.Local ||
                        native.TrustedNetworkMode ||
                        credentialStore.Exists(
                            native.CredentialId ?? DesktopStartupConfiguration.RemoteCredentialId))
                    {
                        await new DesktopConnectionSettingsStore(destinationSettingsPath)
                            .SaveAsync(native, cancellationToken)
                            .ConfigureAwait(false);
                        return true;
                    }
                }

                string legacySettingsPath = Path.Combine(
                    settingsDirectory,
                    "remote-desktop.json");
                string legacyTokenPath = Path.Combine(
                    settingsDirectory,
                    "remote-desktop-token.txt");
                if (!File.Exists(legacySettingsPath) || !File.Exists(legacyTokenPath))
                {
                    continue;
                }

                await MigrateLauncherSettingsAsync(
                        legacySettingsPath,
                        legacyTokenPath,
                        destinationSettingsPath,
                        credentialStore,
                        decryptToken,
                        cancellationToken)
                    .ConfigureAwait(false);
                return true;
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or
                CryptographicException or FormatException or InvalidDataException)
        {
            throw new DesktopConnectionRequiredException(
                UiText.Get("LegacyConnectionMigrationFailed"));
        }
    }

    private static IEnumerable<string> EnumerateSettingsDirectories(string baseDirectory)
    {
        string fullBaseDirectory = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(baseDirectory));
        yield return Path.Combine(fullBaseDirectory, "local", "settings");

        string? parent = Directory.GetParent(fullBaseDirectory)?.FullName;
        if (parent is null)
        {
            yield break;
        }

        foreach (string legacyProductDirectoryName in LegacyProductDirectoryNames)
        {
            string productDirectory = Path.Combine(parent, legacyProductDirectoryName);
            if (Directory.Exists(productDirectory) &&
                !File.GetAttributes(productDirectory).HasFlag(FileAttributes.ReparsePoint))
            {
                yield return Path.Combine(productDirectory, "local", "settings");
            }
        }
    }

    private static async Task MigrateLauncherSettingsAsync(
        string legacySettingsPath,
        string legacyTokenPath,
        string destinationSettingsPath,
        ISecretStore credentialStore,
        Func<string, string>? decryptToken,
        CancellationToken cancellationToken)
    {
        string settingsJson = await File.ReadAllTextAsync(
                legacySettingsPath,
                cancellationToken)
            .ConfigureAwait(false);
        LegacyRemoteSettings? legacy = JsonSerializer.Deserialize<LegacyRemoteSettings>(
            settingsJson);
        if (string.IsNullOrWhiteSpace(legacy?.AgentUrl))
        {
            throw new InvalidDataException("Legacy remote Agent URL is missing.");
        }

        string protectedToken = (await File.ReadAllTextAsync(
                legacyTokenPath,
                cancellationToken)
            .ConfigureAwait(false)).Trim();
        string token = (decryptToken ?? DecryptPowerShellSecureString)(protectedToken);
        if (token.Length < 32)
        {
            throw new InvalidDataException("Legacy remote credential is invalid.");
        }

        DesktopConnectionSettings migrated = DesktopConnectionSettingsStore.Validate(new(
            DesktopConnectionMode.Remote,
            legacy.AgentUrl,
            RustDeskCompatibilityRelay: true,
            DesktopStartupConfiguration.RemoteCredentialId));
        credentialStore.Save(DesktopStartupConfiguration.RemoteCredentialId, token);
        try
        {
            DesktopConnectionSettingsStore destination = new(destinationSettingsPath);
            await destination.SaveAsync(migrated, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            credentialStore.Delete(DesktopStartupConfiguration.RemoteCredentialId);
            throw;
        }
    }

    private static string DecryptPowerShellSecureString(string protectedToken)
    {
        byte[] protectedBytes = Convert.FromHexString(protectedToken);
        byte[] plainBytes = ProtectedData.Unprotect(
            protectedBytes,
            optionalEntropy: null,
            DataProtectionScope.CurrentUser);
        try
        {
            return Encoding.Unicode.GetString(plainBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    private sealed record LegacyRemoteSettings(string? AgentUrl);
}
