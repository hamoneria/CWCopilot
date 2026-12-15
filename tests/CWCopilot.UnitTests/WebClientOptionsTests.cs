using System.Net;
using System.Text.Json;
using CWCopilot.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace CWCopilot.UnitTests;

public sealed class WebClientOptionsTests
{
    [Fact]
    public void DefaultsToLoopbackAndNeverRequiresBrowserCredential()
    {
        WebClientOptions options = WebClientOptions.FromConfiguration(new ConfigurationManager());

        Assert.True(options.ListenUri.IsLoopback);
        Assert.True(options.AgentUri.IsLoopback);
        Assert.Null(options.AccessToken);
        Assert.False(options.OpenBrowser);
    }

    [Theory]
    [InlineData("http://0.0.0.0:7320")]
    [InlineData("http://192.0.2.10:7320")]
    public void RejectsNonLoopbackBrowserListener(string url)
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Web:Url"] = url;

        Assert.Throws<InvalidOperationException>(
            () => WebClientOptions.FromConfiguration(configuration));
    }

    [Fact]
    public void AllowsExplicitTrustedNetworkListenerForAgentSideWeb()
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Web:Url"] = "http://0.0.0.0:7320";
        configuration["CWCopilot:Web:TrustedNetworkMode"] = "true";

        WebClientOptions options = WebClientOptions.FromConfiguration(configuration);

        Assert.True(options.TrustedNetworkMode);
        Assert.False(options.ListenUri.IsLoopback);
    }

    [Fact]
    public void AcceptsRemoteAgentTokenOnlyInServerConfiguration()
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Web:AgentUrl"] = "http://192.0.2.10:7310";
        configuration["CWCopilot:Web:AgentAccessToken"] =
            "synthetic-viewer-access-token-000000000000";

        WebClientOptions options = WebClientOptions.FromConfiguration(configuration);

        Assert.Equal("192.0.2.10", options.AgentUri.Host);
        Assert.NotNull(options.AccessToken);
    }

    [Fact]
    public void OpensBrowserOnlyWhenLauncherOptsIn()
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Web:OpenBrowser"] = "true";

        WebClientOptions options = WebClientOptions.FromConfiguration(configuration);

        Assert.True(options.OpenBrowser);
    }

    [Fact]
    public void FriendlyCommandLineNamesSelectIndependentAgentWithoutScripts()
    {
        ConfigurationManager configuration = new();
        configuration.AddCommandLine(
        [
            "--listen-url=http://127.0.0.1:17320",
            "--agent-url=http://192.0.2.30:7340",
            "--open-browser=true"
        ]);

        WebClientOptions options = WebClientOptions.FromConfiguration(configuration);

        Assert.Equal("127.0.0.1:17320", options.ListenUri.Authority);
        Assert.Equal("192.0.2.30:7340", options.AgentUri.Authority);
        Assert.True(options.OpenBrowser);
    }

    [Fact]
    public void RejectsPostWithoutLocalCommandHeader()
    {
        DefaultHttpContext context = new();
        context.Request.Method = HttpMethods.Post;

        Assert.False(WebRequestPolicy.IsTrustedCommand(context.Request));

        context.Request.Headers[WebRequestPolicy.CommandHeaderName] =
            WebRequestPolicy.CommandHeaderValue;
        Assert.True(WebRequestPolicy.IsTrustedCommand(context.Request));
    }

    [Fact]
    public void MapsAgentFailureWithoutExposingTechnicalDetails()
    {
        HttpRequestException exception = new(
            "synthetic sensitive transport detail",
            null,
            HttpStatusCode.Forbidden);

        Assert.Equal(StatusCodes.Status403Forbidden, WebRequestPolicy.GetStatusCode(exception));
        Assert.DoesNotContain(
            "sensitive",
            WebRequestPolicy.GetSafeMessage(exception),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MapsIncompleteAgentJsonToRecoverableGatewayFailure()
    {
        JsonException exception = new("Synthetic incomplete response");

        Assert.Equal(StatusCodes.Status502BadGateway, WebRequestPolicy.GetStatusCode(exception));
        Assert.Contains(
            "incomplete response",
            WebRequestPolicy.GetSafeMessage(exception),
            StringComparison.OrdinalIgnoreCase);
    }
}
