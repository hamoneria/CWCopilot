using CWCopilot.Agent;
using Microsoft.Extensions.Configuration;

namespace CWCopilot.UnitTests;

public sealed class AgentOptionsTests
{
    [Theory]
    [InlineData("http://0.0.0.0:7310")]
    [InlineData("http://192.0.2.10:7310")]
    [InlineData("https://example.invalid:7310")]
    [InlineData("http://127.0.0.1:7310/path")]
    public void RejectsRemoteWithoutExplicitProtectedModeOrNonOriginListener(string url)
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Agent:Url"] = url;

        Assert.Throws<InvalidOperationException>(() => AgentOptions.FromConfiguration(configuration));
    }

    [Fact]
    public void AcceptsAllIpv4InterfacesWithStrongAccessToken()
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Agent:Url"] = "http://0.0.0.0:7310";
        configuration["CWCopilot:Agent:RemoteAccessEnabled"] = "true";
        configuration["CWCopilot:Agent:AccessToken"] =
            "synthetic-remote-access-token-000000000000";

        AgentOptions options = AgentOptions.FromConfiguration(configuration);

        Assert.True(options.RemoteAccessEnabled);
        Assert.False(options.ListenUri.IsLoopback);
        Assert.NotNull(options.AccessToken);
    }

    [Fact]
    public void AcceptsExplicitTrustedNetworkWithoutToken()
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Agent:Url"] = "http://0.0.0.0:7310";
        configuration["CWCopilot:Agent:RemoteAccessEnabled"] = "true";
        configuration["CWCopilot:Agent:TrustedNetworkMode"] = "true";

        AgentOptions options = AgentOptions.FromConfiguration(configuration);

        Assert.True(options.RemoteAccessEnabled);
        Assert.True(options.TrustedNetworkMode);
        Assert.Null(options.AccessToken);
    }

    [Theory]
    [InlineData("http://192.0.2.10:7310", "too-short")]
    [InlineData("http://0.0.0.0:7310", "too-short")]
    public void RejectsWeakRemoteToken(string url, string token)
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Agent:Url"] = url;
        configuration["CWCopilot:Agent:RemoteAccessEnabled"] = "true";
        configuration["CWCopilot:Agent:AccessToken"] = token;

        Assert.Throws<InvalidOperationException>(() => AgentOptions.FromConfiguration(configuration));
    }

    [Fact]
    public void AcceptsSeparateRoleCredentialsWithoutLegacyToken()
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Agent:Url"] = "http://0.0.0.0:7310";
        configuration["CWCopilot:Agent:RemoteAccessEnabled"] = "true";
        configuration["CWCopilot:Agent:ViewerAccessToken"] =
            "synthetic-viewer-access-token-000000000000";
        configuration["CWCopilot:Agent:OperatorAccessToken"] =
            "synthetic-operator-access-token-0000000000";
        configuration["CWCopilot:Agent:RobotAccessToken"] =
            "synthetic-robot-access-token-0000000000000";

        AgentOptions options = AgentOptions.FromConfiguration(configuration);

        Assert.Null(options.AccessToken);
        Assert.NotNull(options.ViewerAccessToken);
        Assert.NotNull(options.OperatorAccessToken);
        Assert.NotNull(options.RobotAccessToken);
    }

    [Theory]
    [InlineData("http://127.0.0.1:7310")]
    [InlineData("http://localhost:7310")]
    [InlineData("http://[::1]:7310")]
    public void AcceptsLoopbackHttpOrigins(string url)
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Agent:Url"] = url;

        AgentOptions options = AgentOptions.FromConfiguration(configuration);

        Assert.True(options.ListenUri.IsLoopback);
        Assert.False(options.AutomaticTxCapabilityEnabled);
        Assert.False(options.RemoteAccessEnabled);
    }

    [Fact]
    public void AutomaticTxCapabilityRequiresExplicitConfiguration()
    {
        ConfigurationManager configuration = new();
        configuration["CWCopilot:Agent:AutomaticTxCapabilityEnabled"] = "true";

        AgentOptions options = AgentOptions.FromConfiguration(configuration);

        Assert.True(options.AutomaticTxCapabilityEnabled);
    }

    [Fact]
    public void DirectAgentMigratesExistingProtectedRoleProfile()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-agent-options",
            Guid.NewGuid().ToString("N"));
        string settingsDirectory = Path.Combine(directory, "local", "settings");
        try
        {
            Directory.CreateDirectory(settingsDirectory);
            File.WriteAllText(
                Path.Combine(settingsDirectory, "remote-agent-robot-token.txt"),
                "synthetic-protected-robot");
            File.WriteAllText(
                Path.Combine(settingsDirectory, "remote-agent-operator-token.txt"),
                "synthetic-protected-operator");
            ConfigurationManager configuration = new();

            AgentOptions options = AgentOptions.FromConfiguration(
                configuration,
                directory,
                path => Path.GetFileName(path).Contains("robot", StringComparison.Ordinal)
                    ? "synthetic-robot-access-token-0000000000000"
                    : "synthetic-operator-access-token-0000000000");

            Assert.True(options.RemoteAccessEnabled);
            Assert.True(options.AutomaticTxCapabilityEnabled);
            Assert.Equal("0.0.0.0", options.ListenUri.Host);
            Assert.NotNull(options.RobotAccessToken);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
