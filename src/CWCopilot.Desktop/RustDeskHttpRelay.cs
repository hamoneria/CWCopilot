using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace CWCopilot.Desktop;

internal sealed class RustDeskHttpRelay : IAsyncDisposable
{
    private static readonly byte[] HttpMarker = "HTTP/1."u8.ToArray();
    private readonly TcpListener _listener;
    private readonly string _upstreamHost;
    private readonly int _upstreamPort;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<int, Task> _connections = new();
    private Task? _acceptLoop;
    private int _connectionId;

    private RustDeskHttpRelay(string upstreamHost, int upstreamPort)
    {
        _upstreamHost = upstreamHost;
        _upstreamPort = upstreamPort;
        _listener = new TcpListener(IPAddress.Loopback, 0);
    }

    public Uri LocalUri { get; private set; } = new("http://127.0.0.1/");

    public static RustDeskHttpRelay Start(Uri upstreamUri)
    {
        ArgumentNullException.ThrowIfNull(upstreamUri);
        if (upstreamUri.Scheme != Uri.UriSchemeHttp)
        {
            throw new ArgumentException("RustDesk relay supports HTTP upstream only.", nameof(upstreamUri));
        }

        RustDeskHttpRelay relay = new(upstreamUri.Host, upstreamUri.Port);
        relay._listener.Start();
        int localPort = ((IPEndPoint)relay._listener.LocalEndpoint).Port;
        relay.LocalUri = new Uri($"http://127.0.0.1:{localPort}/");
        relay._acceptLoop = relay.AcceptLoopAsync(relay._lifetime.Token);
        return relay;
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        _listener.Stop();
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        Task[] connections = _connections.Values.ToArray();
        if (connections.Length > 0)
        {
            try
            {
                await Task.WhenAll(connections).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or SocketException or
                OperationCanceledException)
            {
            }
        }

        _lifetime.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is SocketException or
                ObjectDisposedException or OperationCanceledException)
            {
                return;
            }

            int id = Interlocked.Increment(ref _connectionId);
            Task task = HandleAsync(client, cancellationToken);
            _connections[id] = task;
            _ = task.ContinueWith(
                _ =>
                {
                    _connections.TryRemove(id, out Task? ignored);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using (client)
            using (TcpClient upstream = new())
            using (CancellationTokenSource connection =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                client.NoDelay = true;
                upstream.NoDelay = true;
                await upstream.ConnectAsync(_upstreamHost, _upstreamPort, connection.Token)
                    .ConfigureAwait(false);
                await using NetworkStream clientStream = client.GetStream();
                await using NetworkStream upstreamStream = upstream.GetStream();
                Task request = clientStream.CopyToAsync(upstreamStream, connection.Token);
                Task response = CopyResponseAsync(
                    upstreamStream,
                    clientStream,
                    connection.Token);
                _ = await Task.WhenAny(request, response).ConfigureAwait(false);
                connection.Cancel();
                try
                {
                    await Task.WhenAll(request, response).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or SocketException or
            OperationCanceledException)
        {
            // A dropped TCP tunnel terminates only this HTTP connection.
        }
    }

    private static async Task CopyResponseAsync(
        Stream source,
        Stream destination,
        CancellationToken cancellationToken)
    {
        byte[] initial = new byte[8192];
        int count = 0;
        while (count < initial.Length)
        {
            int read = await source.ReadAsync(
                    initial.AsMemory(count, initial.Length - count),
                    cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                return;
            }

            count += read;
            int marker = IndexOf(initial.AsSpan(0, count), HttpMarker);
            if (marker < 0)
            {
                continue;
            }

            await destination.WriteAsync(
                    initial.AsMemory(marker, count - marker),
                    cancellationToken)
                .ConfigureAwait(false);
            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            return;
        }

        throw new InvalidDataException(
            "RustDesk tunnel response did not contain an HTTP/1.x status line.");
    }

    private static int IndexOf(ReadOnlySpan<byte> value, ReadOnlySpan<byte> pattern)
    {
        for (int index = 0; index <= value.Length - pattern.Length; index++)
        {
            if (value[index..].StartsWith(pattern))
            {
                return index;
            }
        }

        return -1;
    }
}
