using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.Storage.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CWCopilot.IntegrationTests;

public sealed class StationReceptionBoundaryTests
{
    [Fact]
    public async Task PassiveReceiveRespectsLeaseRecoversAudioAndStaysStoppedAfterStop()
    {
        string root = Path.Combine(Path.GetTempPath(), "cw-passive-" + Guid.NewGuid().ToString("N"));
        try
        {
            AgentOptions options = new(new(AgentOptions.DefaultUrl));
            await using WebApplication app = await AgentHostApplication.CreateAsync([], new CWCopilotDataPaths(root, root, true),
                options, new(Guid.NewGuid().ToString("N"), options.ListenUri, Guid.NewGuid().ToString("N"), true));
            using PassiveReceiveService receiver = ActivatorUtilities.CreateInstance<PassiveReceiveService>(app.Services);
            OperatorLeaseManager leases = app.Services.GetRequiredService<OperatorLeaseManager>();
            AgentRuntimeState runtime = app.Services.GetRequiredService<AgentRuntimeState>();
            AgentStatusResponse State() => runtime.GetSnapshot(leases.GetSummary());
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            string lease = leases.Acquire("synthetic", 30).LeaseToken;
            await receiver.CheckAsync(deadline.Token);
            Assert.False(State().Audio.IsMonitoring);
            leases.Release(lease);
            await receiver.CheckAsync(deadline.Token);
            Assert.True(State().Audio.IsMonitoring);
            Assert.False(State().Radio.IsTransmitting);
            Assert.Null(State().OperatorLease);
            long? frequency = State().Radio.FrequencyHz;
            AgentAudioMonitorSession monitor = app.Services.GetRequiredService<AgentAudioMonitorSession>();
            await monitor.StopAsync(deadline.Token);
            await receiver.CheckAsync(deadline.Token);
            await receiver.CheckAsync(deadline.Token);
            Assert.False(State().Audio.IsMonitoring);
            await monitor.StartAsync(deadline.Token);
            await receiver.CheckAsync(deadline.Token);
            var hardware = app.Services.GetRequiredService<CWCopilot.Agent.Training.TrainingRadio>();
            hardware.CatDisconnected = true;
            await app.Services.GetRequiredService<Icom7100AgentRadioSession>().RefreshAsync(deadline.Token);
            Assert.Equal(AgentDeviceConnectionState.Faulted, State().Radio.ConnectionState);
            hardware.CatDisconnected = false;
            await receiver.CheckAsync(deadline.Token);
            Assert.True(State().Audio.IsMonitoring);
            Assert.Equal(AgentDeviceConnectionState.Connected, State().Radio.ConnectionState);
            Assert.Equal(frequency, State().Radio.FrequencyHz);
            hardware.AudioDisconnected = true;
            while (State().Audio.ConnectionState != AgentDeviceConnectionState.Faulted)
                await Task.Delay(20, deadline.Token);
            hardware.AudioDisconnected = false;
            await receiver.CheckAsync(deadline.Token);
            Assert.True(State().Audio.IsMonitoring);
            Assert.Equal(frequency, State().Radio.FrequencyHz);
            Assert.False(State().Radio.IsTransmitting);
            await app.Services.GetRequiredService<AgentEmergencyStopService>().ExecuteAsync("synthetic");
            await receiver.CheckAsync(deadline.Token);
            await receiver.CheckAsync(deadline.Token);
            Assert.False(State().Audio.IsMonitoring);
            Assert.False(State().Radio.IsTransmitting);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("tone")]
    [InlineData("time")]
    [InlineData("choice")]
    [InlineData("frequency")]
    [InlineData("wrongClosing")]
    [InlineData("complete")]
    public async Task StationSeparatesContactsAndOnlyLogsConfirmedExchanges(string scenario)
    {
        string root = Path.Combine(Path.GetTempPath(), "cw-rx-" + Guid.NewGuid().ToString("N"));
        try
        {
            TestClock clock = new();
            AgentOptions options = new(new(AgentOptions.DefaultUrl));
            await using WebApplication app = await AgentHostApplication.CreateAsync([], new CWCopilotDataPaths(root, root, true),
                options, new(Guid.NewGuid().ToString("N"), options.ListenUri, Guid.NewGuid().ToString("N"), true), clock);
            await app.Services.GetRequiredService<AgentStationProfileStore>().UpdateOperatorAsync(new("XX0TEST"));
            StationSessionService session = app.Services.GetRequiredService<StationSessionService>();
            AgentEventHub hub = app.Services.GetRequiredService<AgentEventHub>();
            AgentStationLogbookStore log = app.Services.GetRequiredService<AgentStationLogbookStore>();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            await ((IHostedService)session).StartAsync(deadline.Token);
            try
            {
                while (!session.IsReady) await Task.Delay(10, deadline.Token);
                string lease = app.Services.GetRequiredService<OperatorLeaseManager>().Acquire("synthetic", 300).LeaseToken;
                await session.UpdateAsync(lease, new((await session.GetSnapshotAsync()).Revision, AgentRunMode.SemiAutomatic), default);

                async Task<StationSessionSnapshot> ReceiveAsync(string text, long freq = 14_060_000, double tone = 700)
                {
                    int count = (await session.GetSnapshotAsync()).History.Count;
                    hub.Publish(AgentEventType.CwDecoded, "RX", 0, new(text, tone, 20, 25, freq));
                    while (true)
                    {
                        StationSessionSnapshot state = await session.GetSnapshotAsync(deadline.Token);
                        if (state.History.Count > count) return state;
                        await Task.Delay(10, deadline.Token);
                    }
                }

                async Task ConfirmAsync(string text)
                {
                    await session.RecordTransmitIntentAsync(text, 14_060_000, default);
                    await session.RecordTransmittedAsync(text, 14_060_000);
                }

                if (scenario is "stop" or "tone" or "time")
                {
                    await ReceiveAsync("CQ DE");
                    if (scenario == "stop") hub.Publish(AgentEventType.StopRequested, "STOP", 0);
                    if (scenario == "time") clock.Advance();
                    StationSessionSnapshot split = await ReceiveAsync("XX2TEST K", tone: scenario == "tone" ? 950 : 700);
                    Assert.Null(split.RemoteCallsign);
                    return;
                }
                await ConfirmAsync("TEST TEST");
                clock.Advance();
                StationSessionSnapshot first = await ReceiveAsync("CQ DE XX1TEST K");
                Assert.Equal(first.History[^1].TimestampUtc, first.QsoStartedAtUtc);
                if (scenario == "choice")
                {
                    lease = app.Services.GetRequiredService<OperatorLeaseManager>().Acquire("synthetic", 300).LeaseToken;
                    StationSessionSnapshot both = await ReceiveAsync("CQ DE XX2TEST K");
                    StationSessionSnapshot answer = await session.UpdateAsync(lease, new(both.Revision,
                        AgentRunMode.SemiAutomatic, SelectedReceiveSequence: both.History[^1].Sequence), default);
                    Assert.StartsWith("XX2TEST DE XX0TEST", answer.DraftText, StringComparison.Ordinal);
                    return;
                }
                await ConfirmAsync(first.DraftText);
                StationSessionSnapshot exchange = await ReceiveAsync("XX0TEST DE XX1TEST UR 5NN 5NN BK",
                    scenario == "frequency" ? 7_030_000 : 14_060_000);
                if (scenario == "frequency")
                {
                    Assert.Null(exchange.ReceivedRst);
                    return;
                }
                Assert.Equal("599", exchange.ReceivedRst);
                await ConfirmAsync(exchange.DraftText);
                StationSessionSnapshot closing = await ReceiveAsync("TU 73 SK");
                Assert.Equal(nameof(QsoPhase.AwaitingClosingConfirmation), closing.Phase);
                await ConfirmAsync(scenario == "complete" ? closing.DraftText : "XX2TEST DE XX0TEST 73 SK");
                Assert.Equal(scenario == "complete", (await session.GetSnapshotAsync()).Logged);
                Assert.Equal(scenario == "complete" ? 1 : 0, (await log.ReadAsync()).Count);
            }
            finally { await session.StopAsync(default); }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task StartingRobotDistinguishesUnansweredCqFromAnEstablishedContact(bool expired, bool answered)
    {
        string root = Path.Combine(Path.GetTempPath(), "cw-robot-start-" + Guid.NewGuid().ToString("N"));
        try
        {
            TestClock clock = new();
            AgentOptions options = new(new UriBuilder(AgentOptions.DefaultUrl) { Port = 0 }.Uri)
            { AutomaticTxCapabilityEnabled = true };
            await using WebApplication app = await AgentHostApplication.CreateAsync([], new CWCopilotDataPaths(root, root, true),
                options, new(Guid.NewGuid().ToString("N"), options.ListenUri, Guid.NewGuid().ToString("N"), true), clock);
            await app.Services.GetRequiredService<AgentStationProfileStore>().UpdateOperatorAsync(new("XX0TEST"));
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            await app.StartAsync(deadline.Token);
            try
            {
                StationSessionService service = app.Services.GetRequiredService<StationSessionService>();
                while (!service.IsReady) await Task.Delay(10, deadline.Token);
                OperatorLeaseManager leases = app.Services.GetRequiredService<OperatorLeaseManager>();
                string lease = leases.Acquire("synthetic", 300).LeaseToken;
                StationSessionSnapshot before = await service.GetSnapshotAsync(deadline.Token);
                StationSessionSnapshot cq = await service.UpdateAsync(lease,
                    new(before.Revision, AgentRunMode.SemiAutomatic, PrepareCq: true), deadline.Token);
                const long frequency = 14_060_000;
                await service.RecordTransmitIntentAsync(cq.DraftText, frequency, deadline.Token);
                await service.RecordTransmittedAsync(cq.DraftText, frequency);
                StationSessionSnapshot sent = await service.GetSnapshotAsync(deadline.Token);
                Assert.Equal(nameof(QsoPhase.AwaitingCallAnswer), sent.Phase);
                if (answered)
                {
                    app.Services.GetRequiredService<AgentEventHub>().Publish(AgentEventType.CwDecoded, "RX", 0,
                        new("XX0TEST DE XX1TEST K", 700, 20, 25, frequency));
                    while ((await service.GetSnapshotAsync(deadline.Token)).RemoteCallsign is null)
                        await Task.Delay(10, deadline.Token);
                }
                if (expired) clock.Advance(TimeSpan.FromSeconds(100));
                StationSessionSnapshot state = await service.GetSnapshotAsync(deadline.Token);
                StationSessionSnapshot ready = await service.UpdateAsync(lease,
                    new(state.Revision, AgentRunMode.QsoRobot), deadline.Token);
                StartStationSessionRequest start = new(ready.Revision, AgentRunMode.QsoRobot, new(frequency, InitiateCq: true), true);
                if (answered)
                {
                    await Assert.ThrowsAnyAsync<InvalidOperationException>(() => service.StartAsync(lease, start, deadline.Token));
                    Assert.True(leases.IsOwner(lease));
                    Assert.False(service.AutomationActive);
                    Assert.Equal("XX1TEST", (await service.GetSnapshotAsync(deadline.Token)).RemoteCallsign);
                    return;
                }
                StationSessionSnapshot started = await service.StartAsync(lease, start, deadline.Token);
                Assert.Equal(StationSessionRunState.Starting, started.RunState);
                Assert.Equal(nameof(QsoPhase.Listening), started.Phase);
                Assert.Null(started.QsoStartedAtUtc);
                Assert.Null(started.RemoteCallsign);
                Assert.Null(started.TransmitText);
                Assert.Equal(0, started.AutomaticTransmitAttempts);
                Assert.Equal(Assert.Single(sent.History), Assert.Single(started.History));
                Assert.Equal(ready.DraftText, started.DraftText);
            }
            finally { await app.StopAsync(); }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class TestClock : TimeProvider
    {
        private long _offset;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _offset));
        public void Advance(TimeSpan? elapsed = null) => Interlocked.Add(ref _offset, (elapsed ?? TimeSpan.FromHours(12)).Ticks);
    }
}
