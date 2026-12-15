using CWCopilot.Audio.Diagnostics;

namespace CWCopilot.UnitTests;

public sealed class ContinuousPcmBufferTests
{
    [Fact]
    public async Task PendingReadAfterClearReturnsOnlyFreshFramesWithTheirNewGeneration()
    {
        ContinuousPcmBuffer buffer = new(10, 1, TimeSpan.FromSeconds(1));
        Task<WasapiSampleBlock> pending = buffer.ReadAsync(TimeSpan.FromMilliseconds(300));
        buffer.Append([-1]);
        long oldGeneration = buffer.Generation;
        buffer.Clear();
        buffer.Append([-2, -3, -4], oldGeneration);
        Assert.False(pending.IsCompleted);
        buffer.Append([1, 2, 3]);

        WasapiSampleBlock first = await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(new float[] { 1, 2, 3 }, first.Samples);
        Assert.Equal(buffer.Generation, first.BufferGeneration);
        Assert.NotEqual(oldGeneration, first.BufferGeneration);
    }

    [Fact]
    public async Task RetainsSamplesArrivingBetweenCaptureCallsInOriginalOrder()
    {
        ContinuousPcmBuffer buffer = new(10, 2, TimeSpan.FromSeconds(1));
        buffer.Append([0, 1, 2, 3]);
        Assert.Equal(new float[] { 0, 1, 2, 3 }, (await buffer.ReadAsync(TimeSpan.FromMilliseconds(200))).Samples);

        // Входящие кадры продолжают приходить, пока предыдущий блок обрабатывает DSP.
        buffer.Append([4, 5]);
        buffer.Append([6, 7, 8, 9]);

        WasapiSampleBlock next = await buffer.ReadAsync(TimeSpan.FromMilliseconds(300));
        Assert.Equal(new float[] { 4, 5, 6, 7, 8, 9 }, next.Samples);
        Assert.False(next.Discontinuity);
    }

    [Fact]
    public async Task OverflowKeepsRecentCompleteFramesAndSignalsOneDiscontinuity()
    {
        ContinuousPcmBuffer buffer = new(10, 2, TimeSpan.FromSeconds(1));
        buffer.Append(Enumerable.Range(0, 12).Select(index => (float)index).ToArray());
        buffer.Append(Enumerable.Range(12, 12).Select(index => (float)index).ToArray());

        WasapiSampleBlock first = await buffer.ReadAsync(TimeSpan.FromMilliseconds(500));
        WasapiSampleBlock second = await buffer.ReadAsync(TimeSpan.FromMilliseconds(500));

        Assert.Equal(Enumerable.Range(4, 10).Select(index => (float)index), first.Samples);
        Assert.Equal(Enumerable.Range(14, 10).Select(index => (float)index), second.Samples);
        Assert.True(first.Discontinuity);
        Assert.False(second.Discontinuity);
    }

    [Fact]
    public async Task CancellationAndStoppedCaptureWakeWaitingReader()
    {
        ContinuousPcmBuffer buffer = new(8000, 1, TimeSpan.FromSeconds(2));
        using CancellationTokenSource cancellation = new();
        Task<WasapiSampleBlock> cancelled = buffer.ReadAsync(TimeSpan.FromMilliseconds(100), cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

        Task<WasapiSampleBlock> stopped = buffer.ReadAsync(TimeSpan.FromMilliseconds(100));
        buffer.Complete();
        await Assert.ThrowsAsync<InvalidOperationException>(() => stopped);
    }
}
