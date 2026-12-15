using System.Net;
using System.Text;
using CWCopilot.Agent.Client;

namespace CWCopilot.UnitTests;

public sealed class RemoteAudioClientTests
{
    [Fact]
    public async Task CancellingSilentAudioStreamInterruptsPendingReadAndClosesResponse()
    {
        using WaitingStream stream = new();
        using HttpClient http = new(new AudioHandler(stream)) { Timeout = Timeout.InfiniteTimeSpan };
        AgentApiClient client = new(http);
        using CancellationTokenSource cancellation = new();
        await using var iterator = client.WatchAudioAsync(cancellation.Token).GetAsyncEnumerator();
        Task<bool> read = iterator.MoveNextAsync().AsTask();
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(stream.Closed);
    }

    [Theory]
    [InlineData("{\"sampleRate\":16000,\"channels\":1,\"pcm16\":null}\n")]
    [InlineData("{\"sampleRate\":16000,\"channels\":1,\"pcm16\":\"AQ==\"}\n")]
    public async Task InvalidPcmPacketProducesHandledTransportError(string json)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(json));
        using HttpClient http = new(new AudioHandler(stream));
        AgentApiClient client = new(http);
        await using var iterator = client.WatchAudioAsync().GetAsyncEnumerator();

        await Assert.ThrowsAsync<InvalidDataException>(() => iterator.MoveNextAsync().AsTask());
    }

    [Fact]
    public async Task OversizedUnterminatedPacketIsRejectedBeforeReadingUnlimitedData()
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(new string(' ', 256_000)));
        using HttpClient http = new(new AudioHandler(stream));
        AgentApiClient client = new(http);
        await using var iterator = client.WatchAudioAsync().GetAsyncEnumerator();

        await Assert.ThrowsAsync<InvalidDataException>(() => iterator.MoveNextAsync().AsTask());
    }

    private sealed class AudioHandler(Stream stream) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
    }

    private sealed class WaitingStream : Stream
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Closed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }
}
