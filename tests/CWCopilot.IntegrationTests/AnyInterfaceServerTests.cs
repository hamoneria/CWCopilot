using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CWCopilot.Agent;
using CWCopilot.Agent.Client;
using CWCopilot.Storage.Settings;

namespace CWCopilot.IntegrationTests;

public sealed class AnyInterfaceServerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WildcardServerSupportsLocalAndNetworkClients(bool trusted)
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-network-" + Guid.NewGuid().ToString("N"));
        const string localToken = "synthetic-local-token-0000000000000000000000000";
        string passwordToken = LaunchAccessSecret.Encode(LaunchAccessMode.Password, "Synthetic test password")!;
        AgentOptions options = new(new("http://[::]:0"))
        {
            RemoteAccessEnabled = true,
            AccessToken = localToken,
            RobotAccessToken = trusted ? null : passwordToken,
            PasswordlessOnAllNetworkInterfaces = trusted,
            PasswordlessRole = AgentAccessRole.Robot
        };
        var app = await AgentHostApplication.CreateAsync([], new(root, root, true), options,
            new("synthetic-network", new("http://127.0.0.1:1"), localToken, true));
        try
        {
            await app.StartAsync();
            int port = new Uri(app.Urls.Single()).Port;
            foreach (string host in new[] { "127.0.0.1", "[::1]", "127.0.0.2" })
            {
                using HttpClient http = CreateHttp();
                using HttpClient anonymousHttp = CreateHttp();
                AgentApiClient local = new(http, new($"http://{host}:{port}"), localToken);
                Assert.Equal("Robot", (await local.GetHealthAsync()).AccessRole);
                AgentApiClient anonymous = new(anonymousHttp, new($"http://{host}:{port}"));
                Assert.Equal(HttpStatusCode.Unauthorized, (await Assert.ThrowsAsync<HttpRequestException>(() => anonymous.GetHealthAsync())).StatusCode);
            }
            var addresses = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)).Distinct();
            foreach (IPAddress address in addresses)
            {
                using HttpClient http = CreateHttp();
                using HttpClient wrongHttp = CreateHttp();
                AgentApiClient remote = new(http, new($"http://{address}:{port}"), trusted ? null : passwordToken);
                Assert.Equal("Robot", (await remote.GetHealthAsync()).AccessRole);
                var lease = await remote.AcquireLeaseAsync(new("synthetic-client"));
                await remote.ReleaseLeaseAsync(lease.LeaseToken);
                AgentApiClient wrong = new(wrongHttp, new($"http://{address}:{port}"), "wrong-password");
                Assert.Equal(HttpStatusCode.Unauthorized, (await Assert.ThrowsAsync<HttpRequestException>(() => wrong.GetHealthAsync())).StatusCode);
            }
        }
        finally { await app.StopAsync(); await app.DisposeAsync(); Directory.Delete(root, true); }
    }
    private static HttpClient CreateHttp() => new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };
}
