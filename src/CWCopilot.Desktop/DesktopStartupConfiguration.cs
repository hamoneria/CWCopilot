using System.IO;
using CWCopilot.Agent.Client;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

internal sealed record DesktopStartupConfiguration(
    Uri AgentUri,
    string? AccessToken,
    bool RemoteAgent,
    bool RustDeskCompatibilityRelay = false,
    string StationProfileId = "default",
    string StationProfileName = "Primary node",
    string AgentStationProfileId = "default",
    string AgentStationProfileName = "Primary station",
    string? ServerId = null,
    bool IsTraining = false,
    bool ReadOnlyObserver = false,
    Uri? DisplayAgentUri = null)
{
    public const string RemoteCredentialId = "agent-access";
    public static string RemoteCredentialPrefix =>
        DesktopInstanceContext.CredentialPrefix("Remote");

    public static DesktopStartupConfiguration FromEnvironment()
    {
        string value = Environment.GetEnvironmentVariable(
                "CWCopilot__Desktop__AgentUrl") ??
            AgentApiClient.DefaultBaseAddress.AbsoluteUri;
        Uri uri = ValidateUri(value);
        string? configured = Environment.GetEnvironmentVariable(
            "CWCopilot__Desktop__RemoteAgent");
        bool remoteAgent = bool.TryParse(configured, out bool explicitRemote)
            ? explicitRemote
            : !uri.IsLoopback;
        string? accessToken = Environment.GetEnvironmentVariable(
            "CWCopilot__Desktop__AgentAccessToken")?.Trim();
        string stationProfileId = NormalizeStationProfileId(
            Environment.GetEnvironmentVariable("CWCopilot__Desktop__StationProfileId"));

        return new DesktopStartupConfiguration(
            uri,
            string.IsNullOrWhiteSpace(accessToken) ? null : accessToken,
            remoteAgent,
            StationProfileId: stationProfileId,
            StationProfileName: "Environment node");
    }

    public static async Task<DesktopStartupConfiguration> LoadAsync(
        string baseDirectory,
        ISecretStore? credentialStore = null,
        CancellationToken cancellationToken = default)
    {
        if (ProductLaunchContext.Configuration is { } productConfiguration) return productConfiguration;
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        if (!string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable("CWCopilot__Desktop__AgentUrl")))
        {
            return FromEnvironment();
        }

        CWCopilotDataPaths dataPaths = DesktopInstanceContext.ResolveDataPaths(baseDirectory);
        string settingsPath = Path.Combine(
            dataPaths.UserSettingsDirectory,
            "desktop-connection.json");
        credentialStore ??= new WindowsCredentialManagerStore(RemoteCredentialPrefix);
        await LegacyDesktopConnectionMigrator.TryMigrateAsync(
                baseDirectory,
                settingsPath,
                credentialStore,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        DesktopConnectionSettingsStore settingsStore = new(settingsPath);
        DesktopConnectionSettings settings = await settingsStore.LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        if (settings.RequiresAgentReconfiguration)
        {
            throw new DesktopConnectionRequiredException(
                UiText.Get("LegacySimulationConnectionRequiresReconfiguration"));
        }
        Uri uri = ValidateUri(settings.AgentUrl);
        if (settings.Mode == DesktopConnectionMode.Local)
        {
            return new DesktopStartupConfiguration(
                uri,
                null,
                RemoteAgent: false,
                StationProfileId: settings.StationProfileId,
                StationProfileName: settings.StationProfileName);
        }

        string? token = settings.TrustedNetworkMode
            ? null
            : credentialStore.Read(settings.CredentialId ?? RemoteCredentialId);
        if (!settings.TrustedNetworkMode && string.IsNullOrWhiteSpace(token))
        {
            throw new DesktopConnectionRequiredException(
                UiText.Get("RemoteCredentialMissing"));
        }

        return new DesktopStartupConfiguration(
            uri,
            token,
            RemoteAgent: true,
            settings.RustDeskCompatibilityRelay,
            settings.StationProfileId,
            settings.StationProfileName);
    }

    public void ApplyToProcessEnvironment()
    {
        Environment.SetEnvironmentVariable(
            "CWCopilot__Desktop__AgentUrl",
            AgentUri.AbsoluteUri.TrimEnd('/'));
        Environment.SetEnvironmentVariable(
            "CWCopilot__Desktop__RemoteAgent",
            RemoteAgent.ToString());
        Environment.SetEnvironmentVariable(
            "CWCopilot__Desktop__AgentAccessToken",
            AccessToken);
        Environment.SetEnvironmentVariable(
            "CWCopilot__Desktop__StationProfileId",
            StationProfileId);
    }

    private static Uri ValidateUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException(
                "Desktop Agent URL must be an HTTP(S) origin without a path or credentials.");
        }

        return uri;
    }

    private static string NormalizeStationProfileId(string? value)
    {
        string normalized = string.IsNullOrWhiteSpace(value) ? "default" : value.Trim();
        if (normalized.Length is < 1 or > 64 ||
            !normalized.All(static character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            throw new InvalidOperationException("Desktop station profile id is invalid.");
        }

        return normalized;
    }
}

internal sealed class DesktopConnectionRequiredException(string message) :
    InvalidOperationException(message);
