using CWCopilot.Agent;
using CWCopilot.Agent.Training;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;
using CWCopilot.Audio.Signal;
using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;
using CWCopilot.Storage.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CWCopilot.IntegrationTests;

public sealed class TrainingSamplerResumeTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task DelayedFirstCaptureAfterResumeKeepsNewPcmButDiscardsOldPcm(bool remote, bool retune)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-resume-" + Guid.NewGuid().ToString("N"));
        ManualClock clock = new();
        const string token = "synthetic-training-resume-token-000000000000000000";
        WebApplication app = await AgentHostApplication.CreateAsync([], new(directory, directory, true),
            new(new("http://127.0.0.1:0")) { AccessToken = token },
            new("synthetic-room", new("http://127.0.0.1:1"), token, true), clock);
        try
        {
            await app.StartAsync();
            TrainingEther ether = app.Services.GetRequiredService<TrainingEther>();
            ether.Configure(new(0, 1));
            using TrainingRadio radio = new(new("synthetic-receiver", new(app.Urls.Single()), token, !remote), ether, clock);
            await using IAgentAudioSampler sampler = radio.Create(TrainingRadio.AudioId);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
            await sampler.StartAsync(TimeSpan.Zero, deadline.Token);
            clock.Advance(TimeSpan.FromMilliseconds(100));
            _ = await sampler.CaptureAsync(TimeSpan.FromMilliseconds(100), deadline.Token);
            // Старый звук существует до границы resume и не должен воспроизводиться снова.
            ether.Transmit(new("synthetic-old", 14_060_000, Enumerable.Repeat(0.25f, 1600).ToArray()));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            long frequency = retune ? 7_030_000 : 14_060_000;
            if (retune)
            {
                await using ICivTransport cat = radio.Create(new Icom7100Settings());
                await cat.OpenAsync(deadline.Token);
                await cat.ExchangeAsync(Icom7100Civ.CreateSetFrequencyFrame(new RadioFrequency(frequency)),
                    _ => true, TimeSpan.FromSeconds(1), deadline.Token);
            }
            await sampler.DiscardBufferedAudioAsync(deadline.Token);
            float[] original = CwPcmGenerator.Generate("XX1TEST", 24);
            ether.Transmit(new("synthetic-new", frequency, original));
            // Продвигается время эфира, но задача захвата ещё не выполнялась.
            clock.Advance(TimeSpan.FromMilliseconds(220));
            WasapiSampleBlock first = await sampler.CaptureAsync(TimeSpan.FromMilliseconds(100), deadline.Token);
            bool lost120Milliseconds = first.Samples.SequenceEqual(original.Skip(960).Take(first.Samples.Length));
            List<float> captured = [.. first.Samples];
            while (captured.Count < original.Length + 16000)
            {
                clock.Advance(TimeSpan.FromMilliseconds(100));
                captured.AddRange((await sampler.CaptureAsync(TimeSpan.FromMilliseconds(100), deadline.Token)).Samples);
            }
            CwAudioDecodeResult decoded = CwAudioDecoder.Decode(captured.ToArray(), 8000, 1, 700);
            Assert.True(captured.Take(original.Length).SequenceEqual(original),
                $"Remote={remote}; first frame starts at120ms={lost120Milliseconds}; decoded={decoded.Text}");
            Assert.False(first.Discontinuity);
            Assert.Equal("XX1TEST", decoded.Text);
            await app.StopAsync();
        }
        finally
        {
            await app.DisposeAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task StopOrCancellationInterruptsAnUnresponsiveRoomDuringResume(bool cancelRequest, bool initialStart)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-resume-stop-" + Guid.NewGuid().ToString("N"));
        const string token = "synthetic-training-resume-token-000000000000000000";
        WebApplication app = await AgentHostApplication.CreateAsync([], new(directory, directory, true),
            new(new("http://127.0.0.1:0")) { AccessToken = token },
            new("synthetic-room", new("http://127.0.0.1:1"), token, true));
        bool stall = false;
        TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Use(async (context, next) =>
        {
            if (stall && context.Request.Path == "/training/v1/audio")
            {
                context.Request.EnableBuffering();
                TrainingAudioRequest? request = await context.Request.ReadFromJsonAsync<TrainingAudioRequest>();
                context.Request.Body.Position = 0;
                if (request?.Count == 80)
                {
                    blocked.TrySetResult();
                    try { await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted); }
                    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
                    return;
                }
            }
            await next();
        });
        try
        {
            await app.StartAsync();
            using TrainingRadio remote = new(new("synthetic-receiver", new(app.Urls.Single()), token));
            AgentRuntimeState state = app.Services.GetRequiredService<AgentRuntimeState>();
            OperatorLeaseManager leases = app.Services.GetRequiredService<OperatorLeaseManager>();
            state.UpdateRadio(new("Synthetic", AgentDeviceConnectionState.Connected, 14_060_000, "Cw", false, true, null), leases.GetSummary());
            await using AgentAudioMonitorSession monitor = new(app.Services.GetRequiredService<AgentStationProfileStore>(),
                remote, remote, state, leases, app.Services.GetRequiredService<AgentEventHub>(),
                NullLogger<AgentAudioMonitorSession>.Instance);
            long generation = await monitor.GetStopGenerationAsync();
            if (!initialStart)
            {
                await monitor.StartAsync();
                generation = (await monitor.SuspendForRadioChangeAsync(default))!.Value;
            }
            stall = true;
            using CancellationTokenSource cancellation = new();
            Task<AgentStatusResponse> resume = initialStart ? monitor.StartAsync(cancellation.Token)
                : monitor.StartAsync(generation, cancellation.Token);
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (cancelRequest)
            {
                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resume);
                Assert.False(state.GetSnapshot(leases.GetSummary()).Audio.IsMonitoring);
            }
            Task<AgentStatusResponse> stopped = monitor.StopAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resume);
            Assert.False((await stopped.WaitAsync(TimeSpan.FromSeconds(2))).Audio.IsMonitoring);
            Assert.False((await monitor.StartAsync(generation)).Audio.IsMonitoring);
            await app.StopAsync();
        }
        finally
        {
            await app.DisposeAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task InFlightOldNetworkAudioCannotCrossTheNewReceiveBoundary()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-resume-flight-" + Guid.NewGuid().ToString("N"));
        const string token = "synthetic-training-resume-token-000000000000000000";
        ManualClock clock = new();
        WebApplication app = await AgentHostApplication.CreateAsync([], new(directory, directory, true),
            new(new("http://127.0.0.1:0")) { AccessToken = token },
            new("synthetic-room", new("http://127.0.0.1:1"), token, true), clock);
        TrainingEther ether = app.Services.GetRequiredService<TrainingEther>();
        ether.Configure(new(0, 1));
        TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int hold = 1;
        app.Use(async (context, next) =>
        {
            if (context.Request.Path == "/training/v1/audio")
            {
                context.Request.EnableBuffering();
                TrainingAudioRequest? request = await context.Request.ReadFromJsonAsync<TrainingAudioRequest>();
                context.Request.Body.Position = 0;
                if (request?.Count == 800 && Interlocked.Exchange(ref hold, 0) == 1)
                {
                    TrainingAudioBlock old = ether.Receive(request);
                    blocked.TrySetResult();
                    await release.Task.WaitAsync(context.RequestAborted);
                    await context.Response.WriteAsJsonAsync(old);
                    return;
                }
            }
            await next();
        });
        try
        {
            await app.StartAsync();
            using TrainingRadio remote = new(new("synthetic-receiver", new(app.Urls.Single()), token));
            await using IAgentAudioSampler sampler = remote.Create(TrainingRadio.AudioId);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await sampler.StartAsync(TimeSpan.Zero, deadline.Token);
            ether.Transmit(new("synthetic-old", 14_060_000, Enumerable.Repeat(0.25f, 1600).ToArray()));
            clock.Advance(TimeSpan.FromMilliseconds(100));
            Task<WasapiSampleBlock> pending = sampler.CaptureAsync(TimeSpan.FromMilliseconds(100), deadline.Token);
            await blocked.Task.WaitAsync(deadline.Token);
            clock.Advance(TimeSpan.FromMilliseconds(100));
            await sampler.DiscardBufferedAudioAsync(deadline.Token);
            float[] original = CwPcmGenerator.Generate("XX1TEST", 24);
            ether.Transmit(new("synthetic-new", 14_060_000, original));
            clock.Advance(TimeSpan.FromMilliseconds(220));
            release.TrySetResult();
            WasapiSampleBlock fresh = await pending;
            Assert.Equal(sampler.BufferGeneration, fresh.BufferGeneration);
            Assert.True(fresh.Samples.SequenceEqual(original.Take(fresh.Samples.Length)));
            await app.StopAsync();
        }
        finally
        {
            release.TrySetResult();
            await app.DisposeAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());
        public void Advance(TimeSpan duration) => Interlocked.Add(ref _timestamp, duration.Ticks);
    }

    [Fact]
    public async Task StopBeforePreparationRegistrationPreventsHttpAndDoesNotCancelNextStart()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-early-stop-" + Guid.NewGuid().ToString("N"));
        const string token = "synthetic-training-resume-token-000000000000000000";
        WebApplication app = await AgentHostApplication.CreateAsync([], new(directory, directory, true),
            new(new("http://127.0.0.1:0")) { AccessToken = token },
            new("synthetic-room", new("http://127.0.0.1:1"), token, true));
        int audioRequests = 0;
        app.Use(async (context, next) =>
        {
            if (context.Request.Path == "/training/v1/audio") Interlocked.Increment(ref audioRequests);
            await next();
        });
        using ManualResetEventSlim release = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await app.StartAsync();
            using TrainingRadio remote = new(new("synthetic-receiver", new(app.Urls.Single()), token));
            AgentRuntimeState state = app.Services.GetRequiredService<AgentRuntimeState>();
            OperatorLeaseManager leases = app.Services.GetRequiredService<OperatorLeaseManager>();
            state.UpdateRadio(new("Synthetic", AgentDeviceConnectionState.Connected, 14_060_000, "Cw", false, true, null), leases.GetSummary());
            await using AgentAudioMonitorSession monitor = new(app.Services.GetRequiredService<AgentStationProfileStore>(),
                new PausedDiscovery(remote, entered, release), remote, state, leases,
                app.Services.GetRequiredService<AgentEventHub>(), NullLogger<AgentAudioMonitorSession>.Instance);
            long generation = await monitor.GetStopGenerationAsync();
            Task<AgentStatusResponse> starting = Task.Run(() => monitor.StartAsync());
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task<AgentStatusResponse> stopping = monitor.StopAsync();
            release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting);
            Assert.False((await stopping.WaitAsync(TimeSpan.FromSeconds(2))).Audio.IsMonitoring);
            Assert.Equal(0, Volatile.Read(ref audioRequests));
            Assert.True((await monitor.StartAsync()).Audio.IsMonitoring);
            Assert.True((await monitor.StopAsync(generation)).Audio.IsMonitoring);
            Assert.False((await monitor.StopAsync()).Audio.IsMonitoring);
            await app.StopAsync();
        }
        finally
        {
            release.Set();
            await app.DisposeAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class PausedDiscovery(IAudioDeviceDiscovery inner, TaskCompletionSource entered,
        ManualResetEventSlim release) : IAudioDeviceDiscovery
    {
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices()
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Синтетическая задержка поиска входа.");
            return inner.DiscoverActiveDevices();
        }
    }
}
