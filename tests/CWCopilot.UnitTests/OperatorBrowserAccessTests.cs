using System.Net;
using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;
using Microsoft.AspNetCore.Http;

namespace CWCopilot.UnitTests;

public sealed class OperatorBrowserAccessTests
{
    [Fact]
    public void BrowserPasswordlessRejectsReboundHostAndPreservesNativeTunnel()
    {
        DefaultHttpContext context = new();
        context.Connection.LocalIpAddress = IPAddress.Loopback;
        context.Request.Scheme = "http";
        context.Request.Host = new("unrelated.example.invalid", 7310);
        context.Request.Path = "/api/v1/status";
        AgentOptions options = new(new("http://127.0.0.1:7310")) { PasswordlessOnLoopback = true };
        Assert.True(OperatorWebEndpoints.IsBrowserHostAllowed(context, options, false));
        context.Request.Headers["Sec-Fetch-Site"] = "same-origin";
        Assert.False(OperatorWebEndpoints.IsBrowserHostAllowed(context, options, false));
        context.Request.Host = new("localhost", 7310);
        Assert.True(OperatorWebEndpoints.IsBrowserHostAllowed(context, options, false));
        context.Request.Host = new("127.0.0.1", 7310);
        Assert.True(OperatorWebEndpoints.IsBrowserHostAllowed(context, options, false));
        context.Request.Host = new("192.0.2.1", 7310);
        Assert.False(OperatorWebEndpoints.IsBrowserHostAllowed(context, options, false));
        context.Request.Host = new("station.example.invalid", 7310);
        Assert.True(OperatorWebEndpoints.IsBrowserHostAllowed(context, options with { BrowserHostName = "station.example.invalid" }, false));
    }

    [Fact]
    public void ExplicitPasswordAllowsProxyHostButNeverCrossSiteOrigin()
    {
        DefaultHttpContext context = new();
        context.Request.Scheme = "http";
        context.Request.Host = new("station.example.invalid");
        context.Request.Headers.Origin = "https://station.example.invalid";
        context.Request.Headers[AgentProtocol.AccessTokenHeaderName] = "synthetic-operator-password-digest";
        AgentOptions options = new(new("http://127.0.0.1:7310")) { RobotAccessToken = "synthetic-operator-password-digest" };
        Assert.True(OperatorWebEndpoints.HasExplicitCredential(context.Request, options));
        Assert.True(OperatorWebEndpoints.IsBrowserOriginAllowed(context.Request, true));
        Assert.True(OperatorWebEndpoints.IsBrowserHostAllowed(context, options, true));
        context.Request.Headers.Origin = "https://unrelated.example.invalid";
        Assert.False(OperatorWebEndpoints.IsBrowserOriginAllowed(context.Request, true));
        context.Request.Headers.Origin = "https://station.example.invalid";
        context.Request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.False(OperatorWebEndpoints.IsBrowserOriginAllowed(context.Request, true));
    }

    [Theory]
    [InlineData("https://station.example.invalid")]
    [InlineData("*.example.invalid")]
    [InlineData("station.example.invalid:7310")]
    [InlineData("station.example.invalid/path")]
    [InlineData("station..invalid")]
    public void BrowserAliasRejectsAnythingExceptAStrictHost(string host) =>
        Assert.Throws<InvalidDataException>(() => LaunchProfileStore.NormalizeBrowserHostName(host));

    [Fact]
    public void OldLocalProfileWithoutUserPasswordMigratesWithoutExposingNetworkOrChangingMonitorRights()
    {
        string root = Path.Combine(Path.GetTempPath(), "cw-browser-migration-" + Guid.NewGuid().ToString("N"));
        try
        {
            LaunchProfileStore store = new(root);
            LaunchProfile local = new()
            {
                Name = "Synthetic local",
                Role = LaunchRole.Local,
                AccessMode = LaunchAccessMode.Password,
                LocalCredentialId = "synthetic-internal-id",
                MonitorOnly = true
            };
            LaunchProfile password = local with { Id = Guid.NewGuid().ToString("N"), RoomCredentialId = "synthetic-password-id" };
            LaunchProfile remote = local with { Id = Guid.NewGuid().ToString("N"), AllowNetwork = true };
            LaunchProfile advanced = local with { Id = Guid.NewGuid().ToString("N"), AccessMode = LaunchAccessMode.Token };
            store.Save(new(1, 0, local.Id, [local, password, remote, advanced]));
            LaunchProfile[] result = store.Load().Profiles;
            Assert.Equal(LaunchAccessMode.TrustedNetwork, result[0].AccessMode);
            Assert.False(result[0].AllowNetwork);
            Assert.True(result[0].MonitorOnly);
            Assert.Equal(local.LocalCredentialId, result[0].LocalCredentialId);
            Assert.Equal(LaunchAccessMode.Password, result[1].AccessMode);
            Assert.Equal(LaunchAccessMode.Password, result[2].AccessMode);
            Assert.Equal(LaunchAccessMode.Token, result[3].AccessMode);
        }
        finally { Directory.Delete(root, true); }
    }
}
