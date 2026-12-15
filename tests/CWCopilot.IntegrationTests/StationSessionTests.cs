using System.Net;
using System.Security.Cryptography;
using System.Text;
using CWCopilot.Agent;
using CWCopilot.Agent.Client;
using CWCopilot.Agent.Training;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;
using CWCopilot.Storage.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class StationSessionTests
{
    [Fact]
    public async Task CompleteSemiautomaticExchangeIsLoggedOnlyAfterFinalConfirmedTransmission()
    {
        await using Station station = await Station.StartAsync();
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot initial = await station.Client.GetStationSessionAsync();
        await station.Client.UpdateStationSessionAsync(lease.LeaseToken, new(initial.Revision, AgentRunMode.SemiAutomatic));
        AgentEventHub events = station.App.Services.GetRequiredService<AgentEventHub>();
        StationSessionService service = station.App.Services.GetRequiredService<StationSessionService>();
        void Receive(string text) => events.Publish(AgentEventType.CwDecoded, "synthetic RX", 0,
            new(text, 700, 20, 25, 14_060_000, 0.99));
        async Task ConfirmDraftAsync(StationSessionSnapshot snapshot)
        {
            await service.RecordTransmitIntentAsync(snapshot.DraftText, 14_060_000, CancellationToken.None);
            await service.RecordTransmittedAsync(snapshot.DraftText, 14_060_000);
        }
        Receive("CQ DE XX1TEST K");
        StationSessionSnapshot answer = await WaitForAsync(station.Client,
            static value => value.Phase == nameof(QsoPhase.AwaitingCallReplyConfirmation));
        HttpRequestException busy = await Assert.ThrowsAsync<HttpRequestException>(() =>
            station.Client.UpdateStationSessionAsync(lease.LeaseToken, new(answer.Revision, AgentRunMode.SemiAutomatic, PrepareCq: true)));
        Assert.Equal(HttpStatusCode.BadRequest, busy.StatusCode);
        Assert.Equal(answer.DraftText, (await station.Client.GetStationSessionAsync()).DraftText);
        await ConfirmDraftAsync(answer);
        Receive("XX0TEST DE XX1TEST RST");
        Receive("579 BK");
        StationSessionSnapshot exchange = await WaitForAsync(station.Client,
            static value => value.Phase == nameof(QsoPhase.AwaitingExchangeConfirmation));
        await ConfirmDraftAsync(exchange);
        Receive("XX0TEST DE XX1TEST TU 73 SK");
        StationSessionSnapshot closing = await WaitForAsync(station.Client,
            static value => value.Phase == nameof(QsoPhase.AwaitingClosingConfirmation));
        Assert.False(closing.Logged);
        Assert.Empty((await station.Client.GetLogbookAsync()).Entries);
        await ConfirmDraftAsync(closing);
        StationSessionSnapshot completed = await WaitForAsync(station.Client, static value => value.Logged);
        Assert.Equal(nameof(QsoPhase.Completed), completed.Phase);
        Assert.Equal(StationSessionRunState.Completed, completed.RunState);
        AgentLogbookEntry entry = Assert.Single((await station.Client.GetLogbookAsync()).Entries);
        Assert.Equal("XX1TEST", entry.Callsign);
        Assert.Equal("579", entry.RstReceived);
        Assert.Equal("599", entry.RstSent);
        Assert.Equal(3, completed.History.Count(static item => !item.IsReceived && item.Confirmed));
        await Assert.ThrowsAsync<HttpRequestException>(() => station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(completed.Revision, AgentRunMode.SemiAutomatic, DraftText: "\0", PrepareCq: true)));
        Assert.True((await station.Client.GetStationSessionAsync()).Logged);
        StationSessionSnapshot next = await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(completed.Revision, AgentRunMode.SemiAutomatic, PrepareCq: true));
        Assert.Equal(nameof(QsoPhase.AwaitingCqTransmissionConfirmation), next.Phase);
        Assert.Equal(StationSessionRunState.Idle, next.RunState);
        Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", next.DraftText);
        Assert.Null(next.RemoteCallsign);
        Assert.Null(next.QsoStartedAtUtc);
        Assert.Null(next.TransmitText);
        Assert.False(next.Logged);
        Assert.Equal(completed.History.ToArray(), next.History.ToArray());
        Assert.Equal(entry, Assert.Single((await station.Client.GetLogbookAsync()).Entries));
        await service.RecordTransmitIntentAsync(next.DraftText, 14_060_000, CancellationToken.None);
        StationSessionSnapshot transmitting = await station.Client.GetStationSessionAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(transmitting.Revision, AgentRunMode.SemiAutomatic, ResetQso: true)));
        await service.RecordTransmittedAsync(next.DraftText, 14_060_000);
        StationSessionSnapshot sent = await station.Client.GetStationSessionAsync();
        Assert.Equal(nameof(QsoPhase.AwaitingCallAnswer), sent.Phase);
        Assert.Equal(4, sent.History.Count(static item => !item.IsReceived && item.Confirmed));
    }

    [Fact]
    public async Task PausingDuringVirtualTransmissionWaitsForConfirmedRxWithoutBlockingRequest()
    {
        await using Station station = await Station.StartAsync();
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot original = await station.Client.GetStationSessionAsync();
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(original.Revision, AgentRunMode.QsoRobot,
            new(14_060_000, WordsPerMinute: 48, InitiateCq: true, MaximumCqCalls: 1, ListenBeforeTransmitSeconds: 0), true));
        StationSessionSnapshot transmitting = await WaitForAsync(station.Client, static value => value.TransmitStartedAtUtc is not null);
        Assert.NotNull(transmitting.TransmitText);
        Assert.Contains(transmitting.History, static item => !item.IsReceived && !item.Confirmed);
        Assert.True(station.App.Services.GetRequiredService<TrainingRadio>().IsTransmitting);
        StationSessionSnapshot pausing = await station.Client.PauseStationSessionAsync(new());
        Assert.Equal(StationSessionRunState.Pausing, pausing.RunState);
        Assert.NotNull((await station.Client.GetStatusAsync()).OperatorLease);
        StationSessionSnapshot paused = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Null(paused.TransmitStartedAtUtc);
        Assert.Null(paused.TransmitText);
        Assert.Single(paused.History, static item => !item.IsReceived && item.Confirmed);
        Assert.False(station.App.Services.GetRequiredService<TrainingRadio>().IsTransmitting);
        Assert.Null((await station.Client.GetStatusAsync()).OperatorLease);
    }

    [Fact]
    public async Task ServerAiRequiresPrivacyConsentAndRestrictsConversationHistory()
    {
        await using Station station = await Station.StartAsync();
        AiProviderSettingsStore ai = new(Path.Combine(new CWCopilotDataPaths(station.Root, station.Root, true).MachineSettingsDirectory,
            "ai-provider.json"));
        await ai.SaveAsync(new() { Enabled = true, PreviewEnabled = false, ProviderId = "openai", MaximumHistoryTurns = 2 });
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot original = await station.Client.GetStationSessionAsync();
        StartStationSessionRequest request = new(original.Revision, AgentRunMode.AiRobot,
            new(14_060_000, MaximumAiHistoryTurns: 20), true);
        await Assert.ThrowsAsync<HttpRequestException>(() => station.Client.StartStationSessionAsync(lease.LeaseToken, request));
        Assert.True(station.App.Services.GetRequiredService<OperatorLeaseManager>().IsOwner(lease.LeaseToken));
        await ai.SaveAsync(new() { Enabled = true, PreviewEnabled = false, MaximumHistoryTurns = 2 });
        StationSessionSnapshot started = await station.Client.StartStationSessionAsync(lease.LeaseToken, request);
        Assert.Equal(2, started.Automation!.MaximumAiHistoryTurns);
        await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Running);
        await station.Client.PauseStationSessionAsync(new());
        Assert.Null((await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused)).ErrorCode);
    }

    [Fact]
    public async Task DisconnectedControllerLeavesServerRobotRunningAndTwoObserversSeeSameState()
    {
        await using Station station = await Station.StartAsync();
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot before = await station.Client.GetStationSessionAsync();
        StationSessionSnapshot started = await station.Client.StartStationSessionAsync(lease.LeaseToken,
            new(before.Revision, AgentRunMode.QsoRobot, new(14_060_000, InitiateCq: false), true));
        Assert.Equal(StationSessionRunState.Starting, started.RunState);
        Assert.False(station.App.Services.GetRequiredService<OperatorLeaseManager>().IsOwner(lease.LeaseToken));
        station.Http.Dispose();
        using HttpClient firstHttp = new();
        using HttpClient secondHttp = new();
        AgentApiClient first = new(firstHttp, station.Origin, Station.Token);
        AgentApiClient second = new(secondHttp, station.Origin, Station.MonitorToken);
        StationSessionSnapshot running = await WaitForAsync(first, static value => value.RunState == StationSessionRunState.Running);
        StationSessionSnapshot observed = await second.GetStationSessionAsync();
        Assert.Equal(running.StationProfileId, observed.StationProfileId);
        Assert.Equal(running.Mode, observed.Mode);
        Assert.Equal(running.RunState, observed.RunState);
        Assert.Equal(running.DeadlineUtc, observed.DeadlineUtc);
        Assert.Equal(running.Automation, observed.Automation);
        HttpRequestException denied = await Assert.ThrowsAsync<HttpRequestException>(() => second.PauseStationSessionAsync(new()));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.NotNull((await first.GetStatusAsync()).OperatorLease);
        await first.PauseStationSessionAsync(new());
        StationSessionSnapshot paused = await WaitForAsync(first, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Null((await first.GetStatusAsync()).OperatorLease);
        Assert.Null(paused.DeadlineUtc);
        Assert.Null(paused.ErrorCode);
    }

    [Fact]
    public async Task EditsRequireLeaseAndRevisionAndPersistForEveryObserver()
    {
        await using Station station = await Station.StartAsync();
        StationSessionSnapshot original = await station.Client.GetStationSessionAsync();
        HttpRequestException denied = await Assert.ThrowsAsync<HttpRequestException>(() => station.Client.UpdateStationSessionAsync(
            "invalid", new(original.Revision, AgentRunMode.SemiAutomatic)));
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot prepared = await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(original.Revision, AgentRunMode.SemiAutomatic, PrepareCq: true));
        Assert.Contains("XX0TEST", prepared.DraftText, StringComparison.Ordinal);
        StationSessionSnapshot edited = await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(prepared.Revision, AgentRunMode.SemiAutomatic, "CQ DE XX0TEST K"));
        HttpRequestException stale = await Assert.ThrowsAsync<HttpRequestException>(() => station.Client.UpdateStationSessionAsync(
            lease.LeaseToken, new(prepared.Revision, AgentRunMode.Manual, "stale overwrite")));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        StationSessionSnapshot current = await station.Client.GetStationSessionAsync();
        Assert.Equal(edited.Revision, current.Revision);
        Assert.Equal("CQ DE XX0TEST K", current.DraftText);
        Assert.True(current.ServerTimeUtc >= edited.ServerTimeUtc);
        Assert.Equal(edited.Revision, (await station.Client.GetStationSessionAsync()).Revision);
        Assert.Empty(current.History);
        Assert.False((await station.Client.GetStatusAsync()).Radio.IsTransmitting);
    }

    [Fact]
    public async Task FormalQsoCanPauseAndResumeOnServerWithoutRepeatingConfirmedExchange()
    {
        await using Station station = await Station.StartAsync();
        StationSessionSnapshot paused = await PauseDuringExchangeAsync(station);
        OperatorLeaseResponse next = await station.Client.AcquireLeaseAsync(new("synthetic new operator", 300));
        await station.Client.StartStationSessionAsync(next.LeaseToken,
            new(paused.Revision, AgentRunMode.QsoRobot, new(14_060_000), true));
        await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Running);
        await station.Client.PauseStationSessionAsync(new());
        StationSessionSnapshot pausedAgain = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Single(pausedAgain.History, static item => !item.IsReceived);
        Assert.Equal(paused.QsoStartedAtUtc, pausedAgain.QsoStartedAtUtc);
        Assert.Equal(paused.Phase, pausedAgain.Phase);
        Assert.Equal(paused.History, pausedAgain.History);
        Assert.Empty((await station.Client.GetLogbookAsync()).Entries);
        Assert.True((await station.Client.GetStatusAsync()).Audio.IsMonitoring);
    }

    [Theory]
    [InlineData("audio")]
    [InlineData("stop")]
    [InlineData("expired")]
    public async Task InterruptedOrExpiredExchangeCannotResumeAutomatically(string reason)
    {
        ShiftedClock clock = new(DateTimeOffset.UtcNow);
        await using Station station = await Station.StartAsync(clock: clock);
        StationSessionSnapshot paused = await PauseDuringExchangeAsync(station);
        if (reason == "stop") await station.Client.StopAsync();
        if (reason == "expired") clock.Advance(TimeSpan.FromSeconds(91));
        OperatorLeaseResponse next = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        if (reason == "audio")
        {
            await station.Client.StopAudioMonitorAsync(next.LeaseToken);
            await station.Client.StartAudioMonitorAsync(next.LeaseToken);
            Assert.True((await station.Client.GetStatusAsync()).Audio.IsMonitoring);
        }
        StationSessionSnapshot current = await station.Client.GetStationSessionAsync();
        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            station.Client.StartStationSessionAsync(next.LeaseToken,
                new(current.Revision, AgentRunMode.QsoRobot, new(14_060_000), true)));
        Assert.Equal("session_contact_stale", AgentApiClient.GetErrorCode(error));
        Assert.Equal(paused.History, (await station.Client.GetStationSessionAsync()).History);
        Assert.Empty((await station.Client.GetLogbookAsync()).Entries);
        Assert.False(station.App.Services.GetRequiredService<TrainingRadio>().IsTransmitting);
    }

    private static async Task<StationSessionSnapshot> PauseDuringExchangeAsync(Station station)
    {
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        // Декодированное сообщение возможно только после запуска непрерывного приёма.
        await station.Client.ConnectRadioAsync(lease.LeaseToken);
        await station.Client.ConfigureReceiveAsync(lease.LeaseToken, new(14_060_000, AgentRadioMode.Cw));
        await station.Client.StartAudioMonitorAsync(lease.LeaseToken);
        StationSessionSnapshot initial = await station.Client.GetStationSessionAsync();
        await station.Client.UpdateStationSessionAsync(lease.LeaseToken, new(initial.Revision, AgentRunMode.SemiAutomatic));
        AgentEventHub events = station.App.Services.GetRequiredService<AgentEventHub>();
        events.Publish(AgentEventType.CwDecoded, "synthetic decode", 0,
            new("CQ DE XX1TEST K", 700, 20, 25, 14_060_000, 0.99));
        StationSessionSnapshot received = await WaitForAsync(station.Client, static value => value.RemoteCallsign == "XX1TEST");
        Assert.Equal(QsoPhase.AwaitingCallReplyConfirmation.ToString(), received.Phase);
        StationSessionService service = station.App.Services.GetRequiredService<StationSessionService>();
        // Подтверждение моделируется в серверной точке после TX→RX; физический передатчик здесь отсутствует.
        await service.RecordTransmitIntentAsync(received.DraftText, 14_060_000, CancellationToken.None);
        await service.RecordTransmittedAsync(received.DraftText, 14_060_000);
        StationSessionSnapshot exchanged = await station.Client.GetStationSessionAsync();
        Assert.Equal(QsoPhase.AwaitingExchange.ToString(), exchanged.Phase);
        await station.Client.StartStationSessionAsync(lease.LeaseToken,
            new(exchanged.Revision, AgentRunMode.QsoRobot, new(14_060_000), true));
        await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Running);
        await station.Client.PauseStationSessionAsync(new());
        StationSessionSnapshot paused = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Equal(QsoPhase.AwaitingExchange.ToString(), paused.Phase);
        Assert.Single(paused.History, static item => !item.IsReceived && item.Confirmed);
        Assert.NotNull(paused.QsoStartedAtUtc);
        Assert.Equal(exchanged.QsoStartedAtUtc, paused.QsoStartedAtUtc);
        Assert.Equal(exchanged.History, paused.History);
        AgentStatusResponse status = await station.Client.GetStatusAsync();
        Assert.Null(status.OperatorLease);
        Assert.True(status.Audio.IsMonitoring);
        return paused;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestartOfRunningSnapshotRequiresFreshConfirmationAndCorruptionIsNotOverwritten(bool robot)
    {
        string root = Path.Combine(Path.GetTempPath(), "cw-session-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            CWCopilotDataPaths paths = new(root, root, true);
            using (StationSessionStore store = new(paths.MachineSettingsDirectory))
            {
                StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"), requireTurnEnd: true);
                assistant.PrepareOutgoingCq();
                StationSessionSnapshot snapshot = new("default", 8, robot ? AgentRunMode.QsoRobot : AgentRunMode.Manual,
                    robot ? StationSessionRunState.Running : StationSessionRunState.Idle,
                    assistant.Phase.ToString(), "transmitting", null, assistant.PendingSuggestion!.Text, null, "599",
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1), false, [], [],
                    TransmitStartedAtUtc: DateTimeOffset.UtcNow, TransmitText: assistant.PendingSuggestion.Text);
                await store.SaveAsync(new(1, snapshot, assistant.ExportState(), new(14_060_000)));
            }
            await using (Station station = await Station.StartAsync(root))
            {
                StationSessionSnapshot resumed = await station.Client.GetStationSessionAsync();
                Assert.Equal(StationSessionRunState.Paused, resumed.RunState);
                Assert.Equal(robot ? "restart_requires_confirmation" : "restart_transmission_unconfirmed", resumed.ErrorCode);
                Assert.Null(resumed.TransmitText);
                Assert.Null(resumed.TransmitStartedAtUtc);
                Assert.Equal(9, resumed.Revision);
                Assert.Null((await station.Client.GetStatusAsync()).OperatorLease);
                Assert.False(station.App.Services.GetRequiredService<StationSessionService>().AutomationActive);
            }
            string path = Path.Combine(paths.MachineSettingsDirectory, "station-sessions",
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("default")))) + ".json";
            await File.WriteAllTextAsync(path, "{interrupted");
            await using (Station station = await Station.StartAsync(root))
            {
                Assert.Equal(StationSessionRunState.Faulted, (await station.Client.GetStationSessionAsync()).RunState);
                OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
                await Assert.ThrowsAsync<HttpRequestException>(() => station.Client.UpdateStationSessionAsync(lease.LeaseToken,
                    new(0, AgentRunMode.Manual, "must not erase corruption")));
                Assert.Equal("{interrupted", await File.ReadAllTextAsync(path));
                AgentTxSafetyStore safety = station.App.Services.GetRequiredService<AgentTxSafetyStore>();
                safety.MarkUnconfirmed();
                station.App.Services.GetRequiredService<AgentRuntimeState>().RequestStop(null, safeStateConfirmed: false);
                HttpRequestException stale = await Assert.ThrowsAsync<HttpRequestException>(() => station.Client.RecoverStationSessionAsync(
                    lease.LeaseToken, new(99)));
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
                StationSessionSnapshot recovered = await station.Client.RecoverStationSessionAsync(lease.LeaseToken, new(0));
                Assert.True(recovered.Revision > 0);
                Assert.Equal(StationSessionRunState.Paused, recovered.RunState);
                Assert.Equal(AgentRunMode.Manual, recovered.Mode);
                Assert.Empty(recovered.History);
                Assert.True(safety.RequiresRecovery);
                Assert.True((await station.Client.GetStatusAsync()).Radio.IsTransmitting);
                string archive = Assert.Single(Directory.GetFiles(paths.MachineDiagnosticsDirectory, "session-recovery-*.json"));
                Assert.Equal("{interrupted", await File.ReadAllTextAsync(archive));
                station.App.Services.GetRequiredService<AgentEventHub>().Publish(AgentEventType.CwDecoded, "synthetic RX after recovery", 0,
                    new("CQ DE XX2TEST K", 700, 20, 25, 14_060_000, 0.99));
                await WaitForAsync(station.Client, static value => value.RemoteCallsign == "XX2TEST");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task UncertainDecodeDoesNotAdvanceQsoAndSelectingConfirmedHistoryPreparesReply()
    {
        await using Station station = await Station.StartAsync();
        AgentEventHub events = station.App.Services.GetRequiredService<AgentEventHub>();
        events.Publish(AgentEventType.CwDecoded, "synthetic uncertain decode", 0,
            new("CQ DE XX1TEST K", 700, 20, 25, 14_060_000, 0.3));
        events.Publish(AgentEventType.CwDecoded, "synthetic confirmed decode", 0,
            new("CQ DE", 700, 20, 25, 14_060_000, 0.99));
        events.Publish(AgentEventType.CwDecoded, "synthetic confirmed decode", 0,
            new("XX2TEST K", 700, 20, 25, 14_060_000, 0.99));
        StationSessionSnapshot received = await WaitForAsync(station.Client, static value => value.History.Count == 2);
        Assert.Equal("XX2TEST", received.RemoteCallsign);
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot selected = await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(received.Revision, AgentRunMode.SemiAutomatic, SelectedReceiveSequence: received.History[1].Sequence));
        Assert.Contains("XX2TEST", selected.DraftText, StringComparison.Ordinal);
        Assert.Contains("XX0TEST", selected.DraftText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisabledServerAiRejectsStartBeforeTakingClientControl()
    {
        await using Station station = await Station.StartAsync();
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot state = await station.Client.GetStationSessionAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => station.Client.StartStationSessionAsync(lease.LeaseToken,
            new(state.Revision, AgentRunMode.AiRobot, new(14_060_000), true)));
        Assert.True(station.App.Services.GetRequiredService<OperatorLeaseManager>().IsOwner(lease.LeaseToken));
        Assert.False(station.App.Services.GetRequiredService<StationSessionService>().AutomationActive);
    }

    private static async Task<StationSessionSnapshot> WaitForAsync(AgentApiClient client, Func<StationSessionSnapshot, bool> predicate)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        while (true)
        {
            StationSessionSnapshot value = await client.GetStationSessionAsync(timeout.Token);
            if (predicate(value)) return value;
            Assert.NotEqual(StationSessionRunState.Faulted, value.RunState);
            await Task.Delay(25, timeout.Token);
        }
    }

    private sealed class Station : IAsyncDisposable
    {
        public const string Token = "synthetic-session-robot-000000000000000000000000";
        public const string MonitorToken = "synthetic-session-monitor-0000000000000000000000";
        public required string Root { get; init; }
        public required bool OwnsRoot { get; init; }
        public required Uri Origin { get; init; }
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }
        public required AgentApiClient Client { get; init; }
        public static async Task<Station> StartAsync(string? root = null, TimeProvider? clock = null)
        {
            bool ownsRoot = root is null;
            root ??= Path.Combine(Path.GetTempPath(), "cw-session-api-" + Guid.NewGuid().ToString("N"));
            CWCopilotDataPaths paths = new(root, root, true);
            AgentOptions options = new(new("http://127.0.0.1:0"))
            { AccessToken = Token, MonitorAccessToken = MonitorToken, RemoteAccessEnabled = true, AutomaticTxCapabilityEnabled = true };
            WebApplication app = await AgentHostApplication.CreateAsync([], paths, options,
                new(Guid.NewGuid().ToString("N"), new("http://127.0.0.1:1"), Token, true), clock);
            await app.Services.GetRequiredService<AgentStationProfileStore>().UpdateOperatorAsync(new("XX0TEST"));
            await app.StartAsync();
            Uri origin = new(app.Urls.Single());
            HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
            AgentApiClient client = new(http, origin, Token);
            using CancellationTokenSource ready = new(TimeSpan.FromSeconds(10));
            while (!(await client.GetHealthAsync(ready.Token)).Capabilities!.Contains(AgentCapability.StationSession)) await Task.Delay(10, ready.Token);
            return new() { Root = root, OwnsRoot = ownsRoot, Origin = origin, App = app, Http = http, Client = client };
        }
        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
            Http.Dispose();
            if (OwnsRoot) Directory.Delete(Root, true);
        }
    }
}
