using System.Collections.Concurrent;
using System.Threading.Channels;
using CWCopilot.Agent;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;
using CWCopilot.Audio.Signal;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace CWCopilot.UnitTests;

public sealed class AgentContinuousReceptionTests
{
    private static readonly string[] ExpectedReceivedCallsigns = ["XX1TEST", "XX2TEST"];
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealPcmGapCannotPublishAConfidentFragmentAndNextCompleteReplyRecovers(bool gapFollowedBySilence)
    {
        await using Fixture fixture = await Fixture.StartAsync(stampBlocks: true);
        float[] message = CwPcmGenerator.Generate("XX0TEST DE XX1TEST R UR RST 599 599 BK", 24);
        int cut = message.Length / 3;
        await fixture.FeedAsync(message[..cut]);
        await fixture.FeedAsync(gapFollowedBySilence ? new float[20000] : message[(cut + 1600)..], discontinuity: true);
        await fixture.FeedAsync(new float[20000]);
        await fixture.BarrierAsync();
        Assert.Empty(fixture.Decoded);
        AgentDecodedCwMessage[] uncertain = fixture.Events.Where(item => item.UncertainCw is not null).Select(item => item.UncertainCw!).ToArray();
        if (gapFollowedBySilence) Assert.Empty(uncertain);
        else Assert.Contains(uncertain, item => item.Text.Length > 0 && item.Confidence <= 0.49);
        await fixture.FeedMessageAsync("XX2TEST");
        Assert.Equal("XX2TEST", Assert.Single(fixture.Decoded).Text);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstFreshPcmAfterResumeKeepsFirstCharacterWithoutArtificialSilence(bool retune)
    {
        await using Fixture fixture = await Fixture.StartAsync(stampBlocks: true);
        await fixture.FeedAsync(new float[800]);
        long generation = (await fixture.Session.SuspendForRadioChangeAsync(default))!.Value;
        fixture.SetRadio(frequency: retune ? 7_030_000 : 14_060_000);
        await fixture.Session.StartAsync(generation);

        // Никаких 100–200 мс тишины: первый новый блок начинается прямо с первого тире.
        await fixture.FeedAsync(CwPcmGenerator.Generate("XX1TEST", 24));
        await fixture.FeedAsync(new float[20000]);
        await fixture.BarrierAsync();
        Assert.Equal("XX1TEST", Assert.Single(fixture.Decoded).Text);

        // Старый блок, уже доставленный capture-потоком, остаётся запрещён и после resume.
        float[] stale = [.. CwPcmGenerator.Generate("XX0TEST", 24), .. new float[20000]];
        await fixture.Sampler.FeedPreviouslyCapturedAsync(stale, 0, fixture.Timeout.Token);
        await fixture.BarrierAsync();
        Assert.Equal("XX1TEST", Assert.Single(fixture.Decoded).Text);
        Assert.Equal(1, fixture.Factory.Created);
    }

    [Fact]
    public async Task OwnTransmitKeepsCaptureAndPcmButNeverPublishesDecodedOrPreviewText()
    {
        await using Fixture fixture = await Fixture.StartAsync();
        await fixture.FeedMessageAsync("XX1TEST");
        Assert.Equal("XX1TEST", Assert.Single(fixture.Decoded).Text);
        long generation = (await fixture.Session.SuspendForTransmissionAsync(default))!.Value;
        fixture.SetRadio(transmitting: true);
        long before = await fixture.BarrierAsync();
        await using var pcm = fixture.Audio.Subscribe(fixture.Timeout.Token).GetAsyncEnumerator();
        Task<bool> captured = pcm.MoveNextAsync().AsTask();

        await fixture.FeedMessageAsync("XX0TEST");

        Assert.True(await captured);
        Assert.NotEmpty(pcm.Current.Pcm16);
        AgentEvent[] duringTx = fixture.Events.Where(item => item.Sequence > before).ToArray();
        Assert.Contains(duringTx, item => item.AudioVisualization is not null);
        Assert.DoesNotContain(duringTx, item => item.DecodedCw is not null || item.UncertainCw is not null);
        Assert.DoesNotContain(duringTx, item => item.CwReception?.Signals.Any(signal => signal.Text.Length > 0) == true);
        Assert.True(fixture.Snapshot.Audio.IsMonitoring);
        Assert.False(fixture.Sampler.WasDisposed);

        fixture.SetRadio();
        await fixture.Session.StartAsync(generation);
        await fixture.FeedAsync(new float[800]);
        await fixture.FeedMessageAsync("XX2TEST");

        Assert.Equal(ExpectedReceivedCallsigns, fixture.Decoded.Select(item => item.Text));
        Assert.Equal(1, fixture.Factory.Created);
    }

    [Fact]
    public async Task CaptureAlreadyPendingBeforeResumeCannotPublishBufferedOwnTransmit()
    {
        await using Fixture fixture = await Fixture.StartAsync();
        await fixture.FeedAsync(new float[800]);
        long generation = (await fixture.Session.SuspendForTransmissionAsync(default))!.Value;
        await fixture.Session.StartAsync(generation);
        float[] oldMessage = [.. CwPcmGenerator.Generate("XX0TEST", 24), .. new float[20000]];

        // Этот CaptureAsync начался до suspension и доставил старый блок уже после resume.
        await fixture.Sampler.FeedAsync(oldMessage, fixture.Timeout.Token);
        await fixture.BarrierAsync();
        Assert.Empty(fixture.Decoded);
        await fixture.FeedMessageAsync("XX1TEST");
        Assert.Equal("XX1TEST", Assert.Single(fixture.Decoded).Text);
    }

    [Fact]
    public async Task CancellationBeforeTransmitDoesNotCloseCaptureAndCanResumeWithoutAReopen()
    {
        await using Fixture fixture = await Fixture.StartAsync();
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Session.SuspendForTransmissionAsync(cancelled.Token));
        await fixture.FeedMessageAsync("XX1TEST");
        long generation = (await fixture.Session.SuspendForTransmissionAsync(default))!.Value;
        // Радио не начинало TX: отменённая команда возвращает уже подтверждённый RX.
        await fixture.Session.StartAsync(generation);
        await fixture.FeedAsync(new float[800]);
        await fixture.FeedMessageAsync("XX2TEST");

        Assert.Equal(2, fixture.Decoded.Length);
        Assert.Equal(1, fixture.Factory.Created);
        Assert.False(fixture.Sampler.WasDisposed);
    }

    [Fact]
    public async Task UnknownRadioStateAndStopPreventStaleResumeFromEnablingDecoder()
    {
        await using Fixture fixture = await Fixture.StartAsync();
        long generation = (await fixture.Session.SuspendForTransmissionAsync(default))!.Value;
        fixture.SetRadio(transmitting: true, faulted: true);
        await fixture.Session.StartAsync(generation);
        await fixture.Session.StartAsync();
        await fixture.FeedMessageAsync("XX0TEST");
        Assert.Empty(fixture.Decoded);

        await fixture.Session.StopAsync();
        fixture.SetRadio();
        await fixture.Session.StartAsync(generation);

        Assert.False(fixture.Snapshot.Audio.IsMonitoring);
        Assert.True(fixture.Sampler.WasDisposed);
        Assert.Equal(1, fixture.Factory.Created);
    }

    [Fact]
    public async Task RetuneDiscardsPreviousPartialAndOlderResumeCannotUnlockNewSuspension()
    {
        await using Fixture fixture = await Fixture.StartAsync();
        float[] partial = CwPcmGenerator.Generate("XX0TEST", 24);
        await fixture.FeedAsync(partial[..(partial.Length / 2)]);
        long oldGeneration = (await fixture.Session.SuspendForRadioChangeAsync(default))!.Value;
        long generation = (await fixture.Session.SuspendForRadioChangeAsync(default))!.Value;
        fixture.SetRadio(frequency: 7_030_000);
        await fixture.Session.StartAsync(oldGeneration);
        await fixture.FeedMessageAsync("XX0TEST");
        Assert.Empty(fixture.Decoded);

        await fixture.Session.StartAsync(generation);
        await fixture.FeedAsync(new float[800]);
        await fixture.FeedMessageAsync("XX1TEST");

        AgentDecodedCwMessage received = Assert.Single(fixture.Decoded);
        Assert.Equal("XX1TEST", received.Text);
        Assert.Equal(7_030_000, received.RadioFrequencyHz);
        Assert.Equal(1, fixture.Factory.Created);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "cwcopilot-continuous-" + Guid.NewGuid().ToString("N"));
        public CancellationTokenSource Timeout { get; } = new(TimeSpan.FromSeconds(30));
        public ControlledSampler Sampler { get; } = new();
        public SamplerFactory Factory { get; }
        public AgentRuntimeState State { get; } = new(TimeProvider.System);
        public OperatorLeaseManager Leases { get; } = new(TimeProvider.System);
        public AgentEventHub Hub { get; } = new(TimeProvider.System);
        public AgentAudioBroadcastHub Audio { get; } = new(TimeProvider.System);
        public ConcurrentQueue<AgentEvent> Events { get; } = new();
        public AgentAudioMonitorSession Session { get; private set; } = null!;
        private Task _events = Task.CompletedTask;
        public AgentStatusResponse Snapshot => State.GetSnapshot(Leases.GetSummary());
        public AgentDecodedCwMessage[] Decoded => Events.Where(item => item.DecodedCw is not null).Select(item => item.DecodedCw!).ToArray();

        private Fixture() => Factory = new(Sampler);

        public static async Task<Fixture> StartAsync(bool stampBlocks = false)
        {
            Fixture fixture = new();
            fixture.Sampler.StampBlocks = stampBlocks;
            Directory.CreateDirectory(fixture._directory);
            Icom7100SettingsStore hardware = new(Path.Combine(fixture._directory, "hardware.json"));
            await hardware.SaveAsync(new(AudioInputId: "synthetic-pcm", AudioInputDisplayName: "Synthetic PCM"));
            AgentStationProfileStore profiles = new(Path.Combine(fixture._directory, "stations.json"), hardware.FilePath,
                Path.Combine(fixture._directory, "operator.json"));
            fixture.SetRadio();
            fixture.Session = new(profiles, new Discovery(), fixture.Factory, fixture.State, fixture.Leases,
                fixture.Hub, NullLogger<AgentAudioMonitorSession>.Instance, fixture.Audio);
            fixture._events = fixture.CollectAsync();
            await fixture.Session.StartAsync(fixture.Timeout.Token);
            return fixture;
        }

        public void SetRadio(bool transmitting = false, bool faulted = false, long frequency = 14_060_000) =>
            State.UpdateRadio(new("Synthetic", faulted ? AgentDeviceConnectionState.Faulted : AgentDeviceConnectionState.Connected,
                frequency, "Cw", transmitting, true, faulted ? "Synthetic unconfirmed RX" : null), Leases.GetSummary());

        public async Task FeedAsync(float[] samples, bool discontinuity = false)
        {
            for (int start = 0; start < samples.Length; start += 800)
                await Sampler.FeedAsync(samples.AsSpan(start, Math.Min(800, samples.Length - start)).ToArray(), Timeout.Token, discontinuity && start == 0);
        }

        public async Task FeedMessageAsync(string text)
        {
            await FeedAsync(new float[1600]);
            await FeedAsync(CwPcmGenerator.Generate(text, 24));
            await FeedAsync(new float[20000]);
            await BarrierAsync();
        }

        public async Task<long> BarrierAsync()
        {
            AgentEvent marker = Hub.Publish(AgentEventType.StatusChanged, "Synthetic test barrier", Snapshot.Revision);
            while (!Events.Any(item => item.Sequence == marker.Sequence)) await Task.Delay(1, Timeout.Token);
            return marker.Sequence;
        }

        private async Task CollectAsync()
        {
            try { await foreach (AgentEvent item in Hub.Subscribe(Timeout.Token)) Events.Enqueue(item); }
            catch (OperationCanceledException) when (Timeout.IsCancellationRequested) { }
        }

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            await Timeout.CancelAsync();
            await _events;
            Timeout.Dispose();
            Directory.Delete(_directory, true);
        }
    }

    private sealed class Discovery : IAudioDeviceDiscovery
    {
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() =>
            [new("synthetic-pcm", "Synthetic PCM", AudioDeviceFlow.Input, false)];
    }

    private sealed class SamplerFactory(ControlledSampler sampler) : IAgentAudioSamplerFactory
    {
        public int Created { get; private set; }
        public IAgentAudioSampler Create(string deviceId) { Created++; return sampler; }
    }

    private sealed class ControlledSampler : IAgentAudioSampler
    {
        private sealed record Pending(float[] Samples, TaskCompletionSource Processed, long? BufferGeneration, bool Discontinuity);
        private readonly Channel<Pending> _blocks = Channel.CreateUnbounded<Pending>();
        private Pending? _previous;
        private long _generation;
        public bool StampBlocks { get; set; }
        public long? BufferGeneration => StampBlocks ? Interlocked.Read(ref _generation) : null;
        public bool WasDisposed { get; private set; }
        public Task StartAsync(TimeSpan warmupDuration, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task FeedAsync(float[] samples, CancellationToken token, bool discontinuity = false) => FeedPreviouslyCapturedAsync(samples, BufferGeneration, token, discontinuity);
        public async Task FeedPreviouslyCapturedAsync(float[] samples, long? bufferGeneration, CancellationToken token, bool discontinuity = false)
        {
            Pending block = new(samples, new(TaskCreationOptions.RunContinuationsAsynchronously), bufferGeneration, discontinuity);
            await _blocks.Writer.WriteAsync(block, token);
            await block.Processed.Task.WaitAsync(token);
        }
        public async Task<WasapiSampleBlock> CaptureAsync(TimeSpan duration, CancellationToken cancellationToken = default)
        {
            _previous?.Processed.TrySetResult();
            _previous = await _blocks.Reader.ReadAsync(cancellationToken);
            return new(8000, 1, _previous.Samples, _previous.Discontinuity, _previous.BufferGeneration);
        }
        public void DiscardBufferedAudio() => Interlocked.Increment(ref _generation);
        public ValueTask DisposeAsync() { WasDisposed = true; return ValueTask.CompletedTask; }
    }
}
