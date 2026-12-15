[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateRange(1024, 65535)]
    [int]$ListenPort,

    [Parameter(Mandatory = $true)]
    [string]$UpstreamHost,

    [Parameter(Mandatory = $true)]
    [ValidateRange(1, 65535)]
    [int]$UpstreamPort
)

$ErrorActionPreference = 'Stop'

$source = @'
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

public static class CWCopilotRustDeskHttpRelay
{
    private static readonly byte[] HttpMarker = new byte[]
    {
        (byte)'H', (byte)'T', (byte)'T', (byte)'P', (byte)'/', (byte)'1', (byte)'.'
    };

    public static void Run(int listenPort, string upstreamHost, int upstreamPort)
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, listenPort);
        listener.Start();
        Console.WriteLine("CWCopilot RustDesk compatibility relay is ready.");
        Console.Out.Flush();
        while (true)
        {
            TcpClient client = listener.AcceptTcpClient();
            Console.WriteLine("Accepted local HTTP connection.");
            Task.Run(() => HandleAsync(client, upstreamHost, upstreamPort));
        }
    }

    private static async Task HandleAsync(
        TcpClient client,
        string upstreamHost,
        int upstreamPort)
    {
        using (client)
        using (TcpClient upstream = new TcpClient())
        {
            try
            {
                client.NoDelay = true;
                upstream.NoDelay = true;
                await upstream.ConnectAsync(upstreamHost, upstreamPort).ConfigureAwait(false);
                Console.WriteLine("Connected to RustDesk tunnel endpoint.");
                using (NetworkStream clientStream = client.GetStream())
                using (NetworkStream upstreamStream = upstream.GetStream())
                {
                    Task request = clientStream.CopyToAsync(upstreamStream);
                    Task response = CopyResponseAsync(upstreamStream, clientStream);
                    await Task.WhenAny(request, response).ConfigureAwait(false);
                }
            }
            catch (IOException exception)
            {
                Console.Error.WriteLine("Tunnel I/O ended: " + exception.Message);
            }
            catch (SocketException exception)
            {
                Console.Error.WriteLine(
                    "Tunnel socket error: " + exception.SocketErrorCode.ToString());
            }
        }
    }

    private static async Task CopyResponseAsync(Stream source, Stream destination)
    {
        byte[] initial = new byte[8192];
        int count = 0;
        while (count < initial.Length)
        {
            int read = await source.ReadAsync(
                    initial,
                    count,
                    initial.Length - count)
                .ConfigureAwait(false);
            if (read == 0)
            {
                return;
            }

            count += read;
            int marker = IndexOf(initial, count, HttpMarker);
            if (marker < 0)
            {
                continue;
            }

            Console.WriteLine("Discarded tunnel prefix bytes: " + marker.ToString());
            await destination.WriteAsync(initial, marker, count - marker).ConfigureAwait(false);
            await destination.FlushAsync().ConfigureAwait(false);
            await source.CopyToAsync(destination).ConfigureAwait(false);
            return;
        }

        throw new InvalidDataException(
            "RustDesk tunnel response did not contain an HTTP/1.x status line.");
    }

    private static int IndexOf(byte[] value, int valueLength, byte[] pattern)
    {
        for (int index = 0; index <= valueLength - pattern.Length; index++)
        {
            bool match = true;
            for (int patternIndex = 0; patternIndex < pattern.Length; patternIndex++)
            {
                if (value[index + patternIndex] == pattern[patternIndex])
                {
                    continue;
                }

                match = false;
                break;
            }

            if (match)
            {
                return index;
            }
        }

        return -1;
    }
}
'@

Add-Type -TypeDefinition $source -Language CSharp
[CWCopilotRustDeskHttpRelay]::Run($ListenPort, $UpstreamHost, $UpstreamPort)
