using CWCopilot.Agent.Client;

namespace CWCopilot.Web;

public sealed record WebClientOptions(
    Uri ListenUri,
    Uri AgentUri,
    string? AccessToken,
    bool OpenBrowser,
    bool TrustedNetworkMode)
{
    public const string DefaultListenUrl = "http://127.0.0.1:7320";

    public static WebClientOptions FromConfiguration(IConfiguration configuration)
    {
        Uri listenUri = ParseOrigin(
            configuration["CWCopilot:Web:Url"] ??
                configuration["listen-url"] ??
                DefaultListenUrl,
            "Web URL");
        bool trustedNetworkMode = bool.TryParse(
            configuration["CWCopilot:Web:TrustedNetworkMode"] ??
                configuration["trusted-network"],
            out bool configuredTrustedNetwork) && configuredTrustedNetwork;
        if (!listenUri.IsLoopback && !trustedNetworkMode)
        {
            throw new InvalidOperationException(
                "A non-loopback Web listener requires explicit trusted-network mode.");
        }

        Uri agentUri = ParseOrigin(
            configuration["CWCopilot:Web:AgentUrl"] ??
                configuration["agent-url"] ??
                AgentApiClient.DefaultBaseAddress.AbsoluteUri,
            "Agent URL");
        string? token = (
            configuration["CWCopilot:Web:AgentAccessToken"] ??
            configuration["agent-access-token"])?.Trim();
        bool openBrowser = bool.TryParse(
            configuration["CWCopilot:Web:OpenBrowser"] ??
                configuration["open-browser"],
            out bool configuredOpenBrowser) && configuredOpenBrowser;
        return new WebClientOptions(
            listenUri,
            agentUri,
            token,
            openBrowser,
            trustedNetworkMode);
    }

    private static Uri ParseOrigin(string value, string label)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttp ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException($"{label} must be an HTTP origin without credentials or path.");
        }

        return uri;
    }
}
