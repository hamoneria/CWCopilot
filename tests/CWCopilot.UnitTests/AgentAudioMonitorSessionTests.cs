using CWCopilot.Agent;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace CWCopilot.UnitTests;

public sealed class AgentAudioMonitorSessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartsDecodesPublishesAndStopsSyntheticAudio(bool overlappingStation)
    {
        const int sampleRate = 48_000;
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-agent-audio-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "ic7100.json"));
            await store.SaveAsync(
                new Icom7100Settings(
                    AudioInputId: "synthetic-private-endpoint-id",
                    AudioInputDisplayName: "Synthetic USB Audio")
                { CwDecoderToneFrequencyHz = overlappingStation ? 700 : null });
            AgentStationProfileStore stationStore = new(
                Path.Combine(directory, "station-profiles.json"),
                store.FilePath,
                Path.Combine(directory, "operator.json"));
            AudioDeviceInfo device = new(
                "synthetic-private-endpoint-id",
                "Synthetic USB Audio",
                AudioDeviceFlow.Input,
                isDefault: false);
            float[] message = CwAudioDecoderTests.CreateCwAudio(
                "XX0TEST",
                sampleRate,
                wordsPerMinute: 18,
                toneFrequency: 700);
            if (overlappingStation)
            {
                float[] neighbor = CwAudioDecoderTests.CreateCwAudio("XX1TEST", sampleRate, 18, 790);
                message = Enumerable.Range(0, Math.Max(message.Length, neighbor.Length)).Select(index =>
                    (index < message.Length ? message[index] * 0.5f : 0) +
                    (index < neighbor.Length ? neighbor[index] * 2 : 0)).ToArray();
            }
            float[] stream = new float[(sampleRate * 30) + message.Length];
            message.CopyTo(stream, sampleRate * 12);
            FakeAudioSampler sampler = new(CreateBlocks(stream, sampleRate));
            TimeProvider timeProvider = TimeProvider.System;
            AgentRuntimeState state = new(timeProvider);
            OperatorLeaseManager leases = new(timeProvider);
            state.UpdateRadio(
                new AgentRadioStatus(
                    "Synthetic Radio",
                    AgentDeviceConnectionState.Connected,
                    FrequencyHz: 14_063_000,
                    Mode: "Cw",
                    IsTransmitting: false,
                    TransmitInterlockEnabled: true,
                    LastError: null),
                leases.GetSummary());
            AgentEventHub events = new(timeProvider);
            await using AgentAudioMonitorSession session = new(
                stationStore,
                new FakeAudioDiscovery(device),
                new FakeAudioSamplerFactory(sampler),
                state,
                leases,
                events,
                NullLogger<AgentAudioMonitorSession>.Instance);
            // При параллельном сборе покрытия на CI прежнего лимита в 30 с не всегда хватает.
            using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
            Task<AgentEvent> reception = ReadUntilReceptionAsync(events, timeout.Token);
            AgentStatusResponse started;
            try
            {
                started = await session.StartAsync(timeout.Token);
            }
            catch
            {
                await timeout.CancelAsync();
                throw;
            }
            AgentEvent decoded = await reception;

            Assert.Equal(AgentActivity.Receiving, started.Activity);
            Assert.True(started.Audio.IsMonitoring);
            if (overlappingStation)
            {
                Assert.Equal(AgentEventType.Warning, decoded.Type);
                Assert.Equal("cw.low_confidence", decoded.Code);
                Assert.Null(decoded.DecodedCw);
                Assert.NotNull(decoded.UncertainCw);
                Assert.True(decoded.UncertainCw.Confidence < 0.65);
            }
            else
            {
                Assert.Equal("XX0TEST", decoded.DecodedCw?.Text);
                Assert.InRange(decoded.DecodedCw!.ToneFrequencyHz, 690, 710);
                Assert.Equal(14_063_000, decoded.DecodedCw.RadioFrequencyHz);
            }
            Assert.Equal("synthetic-private-endpoint-id", sampler.CreatedForDeviceId);
            AgentStatusResponse live = state.GetSnapshot(leases.GetSummary());
            Assert.NotNull(live.Audio.SignalRmsDbfs);
            Assert.NotNull(live.Audio.SignalPeakDbfs);

            AgentStatusResponse stopped = await session.StopAsync(timeout.Token);
            Assert.Equal(AgentActivity.Idle, stopped.Activity);
            Assert.False(stopped.Audio.IsMonitoring);
            Assert.Equal(AgentDeviceConnectionState.Disconnected, stopped.Audio.ConnectionState);
            Assert.True(sampler.WasDisposed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CancellingPendingReceptionCompletesTheSubscription()
    {
        using CancellationTokenSource cancellation = new();
        Task<AgentEvent> reception = ReadUntilReceptionAsync(
            new AgentEventHub(TimeProvider.System),
            cancellation.Token);
        Assert.False(reception.IsCompleted);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reception.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private static async Task<AgentEvent> ReadUntilReceptionAsync(
        AgentEventHub events,
        CancellationToken cancellationToken)
    {
        // Отмена должна завершить чтение до DisposeAsync у перечислителя.
        await foreach (AgentEvent current in events.Subscribe(cancellationToken))
        {
            if (current.DecodedCw is not null || current.UncertainCw is not null)
            {
                return current;
            }
        }

        throw new InvalidOperationException("Synthetic decoded event was not published.");
    }

    private static List<WasapiSampleBlock> CreateBlocks(
        float[] samples,
        int sampleRate)
    {
        const int blockSeconds = 5;
        int blockSamples = sampleRate * blockSeconds;
        List<WasapiSampleBlock> blocks = [];
        for (int offset = 0; offset < samples.Length; offset += blockSamples)
        {
            int count = Math.Min(blockSamples, samples.Length - offset);
            float[] block = new float[count];
            Array.Copy(samples, offset, block, 0, count);
            blocks.Add(new WasapiSampleBlock(sampleRate, Channels: 1, block));
        }

        return blocks;
    }

    private sealed class FakeAudioDiscovery(AudioDeviceInfo device) : IAudioDeviceDiscovery
    {
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() => [device];
    }

    private sealed class FakeAudioSamplerFactory(FakeAudioSampler sampler)
        : IAgentAudioSamplerFactory
    {
        public IAgentAudioSampler Create(string deviceId)
        {
            sampler.CreatedForDeviceId = deviceId;
            return sampler;
        }
    }

    private sealed class FakeAudioSampler(IReadOnlyList<WasapiSampleBlock> blocks)
        : IAgentAudioSampler
    {
        private readonly Queue<WasapiSampleBlock> _blocks = new(blocks);

        public string? CreatedForDeviceId { get; set; }

        public bool WasDisposed { get; private set; }

        public Task StartAsync(
            TimeSpan warmupDuration,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public async Task<WasapiSampleBlock> CaptureAsync(
            TimeSpan duration,
            CancellationToken cancellationToken = default)
        {
            if (_blocks.Count > 0)
            {
                return _blocks.Dequeue();
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Unreachable synthetic sampler state.");
        }

        public ValueTask DisposeAsync()
        {
            WasDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
