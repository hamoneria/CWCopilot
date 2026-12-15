using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using CWCopilot.Agent;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.UnitTests;

public sealed class RustDeskStationConnectionTests
{
    [Theory]
    [InlineData("Robot")]
    [InlineData("Monitor")]
    [InlineData("Password")]
    public async Task PrefixedTunnelCarriesSettingsEventsAndEnforcesAccess(string access)
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-rustdesk-station-" + Guid.NewGuid().ToString("N"));
        const string localToken = "synthetic-station-local-token-00000000000000000";
        const string password = "synthetic-network-password-token-000000000000000";
        AgentOptions options = new(new Uri("http://127.0.0.1:0"))
        {
            RemoteAccessEnabled = true,
            AccessToken = localToken,
            RobotAccessToken = password,
            PasswordlessOnLoopback = access != "Password",
            PasswordlessRole = access == "Monitor" ? AgentAccessRole.Monitor : AgentAccessRole.Robot
        };
        var app = await AgentHostApplication.CreateAsync([], new(root, root, true), options,
            new("synthetic-tunnel", new Uri("http://127.0.0.1:1"), localToken, true));
        try
        {
            await app.StartAsync();
            await using PrefixedTunnel tunnel = new(new Uri(app.Urls.Single()));
            await using RustDeskHttpRelay relay = RustDeskHttpRelay.Start(tunnel.Address);
            using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
            using HttpClient events = new() { Timeout = Timeout.InfiniteTimeSpan };
            AgentApiClient client = new(http, relay.LocalUri, access == "Password" ? password : null,
                "synthetic-rustdesk-client", events);
            Assert.Equal(access == "Monitor" ? "Monitor" : "Robot", (await client.GetHealthAsync()).AccessRole);
            Assert.True((await client.GetSettingsAsync()).IsTraining);
            if (access == "Monitor")
                await Assert.ThrowsAsync<HttpRequestException>(() => client.AcquireLeaseAsync(new("synthetic-operator")));
            else
            {
                var lease = await client.AcquireLeaseAsync(new("synthetic-operator"));
                await client.ReleaseLeaseAsync(lease.LeaseToken);
            }
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(8));
            await using var stream = client.WatchEventsAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
            Task<bool> next = stream.MoveNextAsync().AsTask();
            AgentEventHub hub = app.Services.GetRequiredService<AgentEventHub>();
            while (!next.IsCompleted && !timeout.IsCancellationRequested)
            {
                hub.Publish(AgentEventType.StatusChanged, "synthetic-tunnel-event", 1);
                await Task.Delay(25);
            }
            Assert.True(await next);
            using HttpClient wrongHttp = new() { Timeout = TimeSpan.FromSeconds(8) };
            AgentApiClient wrong = new(wrongHttp, relay.LocalUri, "wrong-password");
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await Assert.ThrowsAsync<HttpRequestException>(() => wrong.GetHealthAsync())).StatusCode);
        }
        finally { await app.StopAsync(); await app.DisposeAsync(); Directory.Delete(root, true); }
    }

    private sealed class PrefixedTunnel : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _lifetime = new();
        private readonly ConcurrentBag<Task> _connections = [];
        private readonly Task _accept;
        private readonly Uri _upstream;
        public Uri Address { get; }
        public PrefixedTunnel(Uri upstream)
        {
            _upstream = upstream;
            _listener.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
            _accept = AcceptAsync();
        }
        private async Task AcceptAsync()
        {
            try
            {
                while (!_lifetime.IsCancellationRequested)
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync(_lifetime.Token);
                    _connections.Add(ForwardAsync(client));
                }
            }
            catch (OperationCanceledException) { }
        }
        private async Task ForwardAsync(TcpClient client)
        {
            using (client)
            using (TcpClient upstream = new())
            using (CancellationTokenSource connection = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token))
            {
                try
                {
                    await upstream.ConnectAsync(_upstream.Host, _upstream.Port, connection.Token);
                    NetworkStream downstream = client.GetStream();
                    NetworkStream remote = upstream.GetStream();
                    await downstream.WriteAsync("synthetic-RustDesk-prefix"u8.ToArray(), connection.Token);
                    Task request = downstream.CopyToAsync(remote, connection.Token);
                    Task response = remote.CopyToAsync(downstream, connection.Token);
                    await Task.WhenAny(request, response);
                    await connection.CancelAsync();
                    await Task.WhenAll(request, response);
                }
                catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException) { }
            }
        }
        public async ValueTask DisposeAsync()
        {
            await _lifetime.CancelAsync();
            _listener.Stop();
            await _accept;
            await Task.WhenAll(_connections);
            _lifetime.Dispose();
        }
    }
}
