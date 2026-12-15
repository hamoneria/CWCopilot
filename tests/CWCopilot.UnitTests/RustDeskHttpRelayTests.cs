using System.Net;
using System.Net.Sockets;
using System.Text;
using CWCopilot.Desktop;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class RustDeskHttpRelayTests
{
    [Fact]
    public async Task TrainingParticipantUsesRoomRelayAndRejectsHttpsTunnelConfiguration()
    {
        TcpListener upstream = new(IPAddress.Loopback, 0);
        upstream.Start();
        int port = ((IPEndPoint)upstream.LocalEndpoint).Port;
        LaunchProfile profile = new()
        {
            Name = "Synthetic participant",
            Training = true,
            HostsTrainingRoom = false,
            RoomUrl = $"http://127.0.0.1:{port}",
            RustDeskCompatibilityRelay = true
        };
        LaunchProfileStore.Validate(profile);
        Assert.Throws<InvalidDataException>(() => LaunchProfileStore.Validate(profile with { RoomUrl = "https://synthetic.invalid" }));
        Assert.Null(ProductLaunchContext.StartTrainingRoomRelay(profile with { RustDeskCompatibilityRelay = false }));
        Task server = ServePrefixedResponseAsync(upstream);
        await using RustDeskHttpRelay? relay = ProductLaunchContext.StartTrainingRoomRelay(profile);
        using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            Assert.NotNull(relay);
            Assert.Equal("synthetic-ok", await client.GetStringAsync(relay.LocalUri));
            await server;
        }
        finally { upstream.Stop(); }
    }

    [Fact]
    public async Task RemovesTunnelPrefixBeforeHttpStatusLine()
    {
        TcpListener upstream = new(IPAddress.Loopback, 0);
        upstream.Start();
        int port = ((IPEndPoint)upstream.LocalEndpoint).Port;
        Task server = ServePrefixedResponseAsync(upstream);
        await using RustDeskHttpRelay relay = RustDeskHttpRelay.Start(
            new Uri($"http://127.0.0.1:{port}/"));
        using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            string body = await client.GetStringAsync(relay.LocalUri);

            Assert.Equal("synthetic-ok", body);
            await server;
        }
        finally
        {
            upstream.Stop();
        }
    }

    private static async Task ServePrefixedResponseAsync(TcpListener listener)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        await using NetworkStream stream = client.GetStream();
        byte[] request = new byte[4096];
        _ = await stream.ReadAsync(request);
        byte[] response = Encoding.ASCII.GetBytes(
            "synthetic-tunnel-prefix" +
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: text/plain\r\n" +
            "Content-Length: 12\r\n" +
            "Connection: close\r\n\r\n" +
            "synthetic-ok");
        await stream.WriteAsync(response);
        await stream.FlushAsync();
    }
}
