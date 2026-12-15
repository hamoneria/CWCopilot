namespace CWCopilot.Agent;

using CWCopilot.Storage.Settings;

public sealed record AgentOptions(Uri ListenUri)
{
    public const string DefaultUrl = "http://127.0.0.1:7310";

    public bool AutomaticReceive { get; init; }
    public bool AutomaticTxCapabilityEnabled { get; init; }

    public bool RemoteAccessEnabled { get; init; }

    public bool TrustedNetworkMode { get; init; }

    public string? AccessToken { get; init; }

    public string? ViewerAccessToken { get; init; }

    public string? OperatorAccessToken { get; init; }

    public string? RobotAccessToken { get; init; }

    public bool HostedWebEnabled { get; init; }

    public Uri HostedWebListenUri { get; init; } = new("http://127.0.0.1:7320");

    public string? HostedWebExecutablePath { get; init; }

    public bool TrayEnabled { get; init; }
    public string? ProductProfileId { get; init; }
    public string? ProductDataRoot { get; init; }
    public string? BrowserHostName { get; init; }
    public string? MonitorAccessToken { get; init; }
    public string? LocalMonitorAccessToken { get; init; }
    public Uri? AdditionalListenUri { get; init; }
    public string? PasswordlessListenAddress { get; init; }
    public bool PasswordlessOnAllNetworkInterfaces { get; init; }
    public bool PasswordlessOnLoopback { get; init; }
    public AgentAccessRole PasswordlessRole { get; init; } = AgentAccessRole.Monitor;
    public AgentAccessRole? PasswordlessLoopbackRole { get; init; }

    public static AgentOptions FromConfiguration(
        IConfiguration configuration,
        string? baseDirectory = null,
        Func<string, string>? protectedSecretReader = null)
    {
        string? configuredUrl = configuration["CWCopilot:Agent:Url"];
        string? accessToken = configuration["CWCopilot:Agent:AccessToken"]?.Trim();
        string? viewerAccessToken = configuration["CWCopilot:Agent:ViewerAccessToken"]?.Trim();
        string? operatorAccessToken = configuration["CWCopilot:Agent:OperatorAccessToken"]?.Trim();
        string? robotAccessToken = configuration["CWCopilot:Agent:RobotAccessToken"]?.Trim();
        bool migratedLauncherProfile = false;
        if (configuredUrl is null && accessToken is null && viewerAccessToken is null &&
            operatorAccessToken is null && robotAccessToken is null &&
            !string.IsNullOrWhiteSpace(baseDirectory))
        {
            string settingsDirectory = CWCopilotDataPaths.Resolve(
                baseDirectory).MachineSettingsDirectory;
            string robotPath = Path.Combine(settingsDirectory, "remote-agent-robot-token.txt");
            if (File.Exists(robotPath))
            {
                protectedSecretReader ??= AgentProtectedSecretReader.Read;
                configuredUrl = "http://0.0.0.0:7310";
                viewerAccessToken = ReadOptionalProtectedSecret(
                    Path.Combine(settingsDirectory, "remote-agent-viewer-token.txt"),
                    protectedSecretReader);
                operatorAccessToken = ReadOptionalProtectedSecret(
                    Path.Combine(settingsDirectory, "remote-agent-operator-token.txt"),
                    protectedSecretReader);
                robotAccessToken = protectedSecretReader(robotPath);
                migratedLauncherProfile = true;
            }
        }

        string value = configuredUrl ?? DefaultUrl;
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttp ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException(
                "Agent URL must be an HTTP origin without a path, query or credentials.");
        }

        bool remoteAccessEnabled = configuration.GetValue(
            "CWCopilot:Agent:RemoteAccessEnabled",
            defaultValue: migratedLauncherProfile);
        bool trustedNetworkMode = configuration.GetValue(
            "CWCopilot:Agent:TrustedNetworkMode",
            defaultValue: false);
        if (!uri.IsLoopback)
        {
            if (!remoteAccessEnabled)
            {
                throw new InvalidOperationException(
                    "A non-loopback Agent URL requires explicit remote access mode.");
            }

            string?[] configuredTokens =
                [accessToken, viewerAccessToken, operatorAccessToken, robotAccessToken];
            if (!trustedNetworkMode &&
                (!configuredTokens.Any(static token => !string.IsNullOrWhiteSpace(token)) ||
                 configuredTokens.Any(static token =>
                    !string.IsNullOrWhiteSpace(token) && token.Length < 32)))
            {
                throw new InvalidOperationException(
                    "Every configured Remote Agent access token must contain at least 32 characters.");
            }
        }
        else
        {
            remoteAccessEnabled = false;
            trustedNetworkMode = false;
            accessToken = null;
            viewerAccessToken = null;
            operatorAccessToken = null;
            robotAccessToken = null;
        }

        bool automaticTxCapabilityEnabled = configuration.GetValue(
            "CWCopilot:Agent:AutomaticTxCapabilityEnabled",
            defaultValue: migratedLauncherProfile);
        string resolvedBaseDirectory = baseDirectory ?? AppContext.BaseDirectory;
        string? webExecutablePath = FindWebExecutable(resolvedBaseDirectory);
        bool hostedWebEnabled = configuration.GetValue(
            "CWCopilot:Agent:HostedWebEnabled",
            defaultValue: webExecutablePath is not null);
        bool directAgentExecutable = string.Equals(
            Path.GetFileNameWithoutExtension(Environment.ProcessPath),
            "CWCopilot.Agent",
            StringComparison.OrdinalIgnoreCase);
        return new AgentOptions(uri)
        {
            AutomaticTxCapabilityEnabled = automaticTxCapabilityEnabled,
            RemoteAccessEnabled = remoteAccessEnabled,
            TrustedNetworkMode = trustedNetworkMode,
            AccessToken = accessToken,
            ViewerAccessToken = viewerAccessToken,
            OperatorAccessToken = operatorAccessToken,
            RobotAccessToken = robotAccessToken,
            BrowserHostName = LaunchProfileStore.NormalizeBrowserHostName(configuration["CWCopilot:Agent:BrowserHostName"]),
            HostedWebEnabled = hostedWebEnabled,
            HostedWebExecutablePath = webExecutablePath,
            HostedWebListenUri = new Uri(
                remoteAccessEnabled
                    ? "http://0.0.0.0:7320"
                    : "http://127.0.0.1:7320"),
            TrayEnabled = configuration.GetValue(
                "CWCopilot:Agent:TrayEnabled",
                defaultValue: directAgentExecutable)
        };
    }

    private static string? ReadOptionalProtectedSecret(
        string path,
        Func<string, string> reader) =>
        File.Exists(path) ? reader(path) : null;

    private static string? FindWebExecutable(string baseDirectory)
    {
        string componentPath = Path.Combine(
            baseDirectory,
            "components",
            "CWCopilot.Web.exe");
        if (File.Exists(componentPath))
        {
            return componentPath;
        }

        string legacyPath = Path.Combine(baseDirectory, "CWCopilot.Web.exe");
        return File.Exists(legacyPath) ? legacyPath : null;
    }
}
