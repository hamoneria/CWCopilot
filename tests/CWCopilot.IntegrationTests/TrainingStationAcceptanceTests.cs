using System.Net;
using System.Net.Http.Json;
using CWCopilot.Agent;
using CWCopilot.Agent.Client;
using CWCopilot.Agent.Training;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Storage.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class TrainingStationAcceptanceTests
{
    [Fact]
    public async Task ParticipantStationProxiesTrainingRoomForRemoteOperatorButNotMonitorChanges()
    {
        await using Station host = await Station.StartAsync("XX0TEST");
        await using Station participant = await Station.StartAsync("XX1TEST", host.Origin);
        TrainingEther room = host.App.Services.GetRequiredService<TrainingEther>();
        Assert.NotNull(await participant.Http.GetFromJsonAsync<TrainingRoomStatus>("training/v1/room"));
        using HttpResponseMessage conditions = await participant.Http.PutAsJsonAsync("training/v1/conditions", new TrainingConditions(0.03));
        Assert.Equal(HttpStatusCode.OK, conditions.StatusCode);
        Assert.Equal(0.03, room.Status.NoiseLevel);
        using HttpResponseMessage started = await participant.Http.PostAsJsonAsync("training/v1/scenarios", new TrainingScenarioRequest("two-signals", Seed: 17));
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Equal(2, room.Status.ActiveTransmissions);
        string response = await started.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Station.Token, response, StringComparison.Ordinal);

        using HttpClient monitor = new() { BaseAddress = participant.Origin };
        monitor.DefaultRequestHeaders.Add(AgentProtocol.AccessTokenHeaderName, new string('m', 48));
        Assert.NotNull(await monitor.GetFromJsonAsync<TrainingRoomStatus>("training/v1/room"));
        using HttpResponseMessage faultChange = await participant.Http.PutAsJsonAsync("training/v1/faults", new TrainingHardwareFaults(true, false));
        Assert.Equal(HttpStatusCode.OK, faultChange.StatusCode);
        TrainingHardwareFaults? visibleFaults = await monitor.GetFromJsonAsync<TrainingHardwareFaults>("training/v1/faults");
        Assert.True(visibleFaults?.CatDisconnected);
        Assert.False(host.App.Services.GetRequiredService<TrainingRadio>().CatDisconnected);
        using HttpResponseMessage deniedFault = await monitor.PutAsJsonAsync("training/v1/faults", new TrainingHardwareFaults(false, false));
        Assert.Equal(HttpStatusCode.Forbidden, deniedFault.StatusCode);
        Assert.True(participant.App.Services.GetRequiredService<TrainingRadio>().CatDisconnected);
        using HttpResponseMessage denied = await monitor.DeleteAsync("training/v1/scenarios");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(2, room.Status.ActiveTransmissions);

        using HttpResponseMessage stopped = await participant.Http.DeleteAsync("training/v1/scenarios");
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        Assert.Equal(0, room.Status.ActiveTransmissions);
        Assert.Equal(0.03, room.Status.NoiseLevel);
        foreach ((string value, HttpStatusCode status) in new[]
        {
            ("-1", HttpStatusCode.BadRequest), ("invalid", HttpStatusCode.BadRequest),
            ("2", HttpStatusCode.BadGateway), ("3", HttpStatusCode.BadGateway)
        })
        {
            using HttpRequestMessage request = new(HttpMethod.Get, "training/v1/room");
            request.Headers.Add("X-CWCopilot-Training-Hop", value);
            using HttpResponseMessage rejected = await participant.Http.SendAsync(request);
            Assert.Equal(status, rejected.StatusCode);
        }
    }

    [Fact]
    public async Task LegacyEventSubscriberDoesNotReceiveUnknownPreviewEventType()
    {
        await using Station station = await Station.StartAsync("XX0TEST");
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using HttpResponseMessage response = await station.Events.GetAsync("api/v1/events", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using StreamReader reader = new(await response.Content.ReadAsStreamAsync(timeout.Token));
        Assert.Equal(": connected", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal(string.Empty, await reader.ReadLineAsync(timeout.Token));
        AgentEventHub hub = station.App.Services.GetRequiredService<AgentEventHub>();
        hub.Publish(AgentEventType.CwReceptionUpdated, "Synthetic preview", 0,
            cwReception: new([], 700, true));
        hub.Publish(AgentEventType.Warning, "Synthetic uncertain reception", 0,
            uncertainCw: new("CQ DE XX1TEST K", 700, 20, 10, Confidence: 0.3));
        Assert.StartsWith("id: ", await reader.ReadLineAsync(timeout.Token), StringComparison.Ordinal);
        Assert.Equal("event: Warning", await reader.ReadLineAsync(timeout.Token));
        string data = (await reader.ReadLineAsync(timeout.Token))!;
        Assert.DoesNotContain("CwReceptionUpdated", data, StringComparison.Ordinal);
        using System.Text.Json.JsonDocument json = System.Text.Json.JsonDocument.Parse(data[6..]);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("decodedCw").ValueKind);
        Assert.Equal("CQ DE XX1TEST K", json.RootElement.GetProperty("uncertainCw").GetProperty("text").GetString());
    }

    [Fact]
    public async Task ReadOnlyObserverCanSubscribeToActualPcmWithoutTakingControl()
    {
        await using Station station = await Station.StartAsync("XX0TEST");
        await station.Api.StartReceiveAsync(new(14_060_000, AgentRadioMode.Cw));
        using HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
        AgentApiClient monitor = new(http, station.Origin, new string('m', 48));
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        await using IAsyncEnumerator<AgentAudioPcmFrame> audio = monitor.WatchAudioAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        Assert.True(await audio.MoveNextAsync());
        Assert.Equal(16000, audio.Current.SampleRate);
        Assert.Equal(1, audio.Current.Channels);
        Assert.NotEmpty(audio.Current.Pcm16);
        Assert.True(audio.Current.Discontinuity);
        Assert.Null((await station.Api.GetStatusAsync()).OperatorLease);
    }

    [Fact]
    public async Task DecoderToneSettingsRequireControlAndSurviveRestart()
    {
        string root;
        AgentCwReceptionSettings expected = new(940, false, 2);
        await using (Station station = await Station.StartAsync("XX0TEST"))
        {
            root = station.Root;
            station.PreserveData = true;
            Assert.Null((await station.Api.GetCwReceptionSettingsAsync()).SelectedToneFrequencyHz);
            await Assert.ThrowsAsync<HttpRequestException>(() => station.Api.ConfigureCwReceptionAsync("invalid-lease", expected));
            await station.ReceiveAsync();
            Assert.Equal(expected, await station.Api.ConfigureCwReceptionAsync(station.Lease!, expected));
        }
        await using Station restarted = await Station.StartAsync("XX0TEST", root: root);
        Assert.Equal(expected, await restarted.Api.GetCwReceptionSettingsAsync());
    }

    [Fact]
    public async Task ReceivePreviewDoesNotBecomeFinalMessageWhenStoppedMidCall()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        await using Station station = await Station.StartAsync("XX0TEST");
        await station.ReceiveAsync();
        List<AgentEvent> received = [];
        TaskCompletionSource preview = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task reader = Task.Run(async () =>
        {
            await foreach (AgentEvent item in station.Api.WatchEventsAsync(timeout.Token))
            {
                received.Add(item);
                if (item.CwReception?.Signals.Any(signal => signal.Text.StartsWith("CQ", StringComparison.Ordinal)) == true)
                    preview.TrySetResult();
                if (item.Code == "audio.stopped") stopped.TrySetResult();
            }
        }, timeout.Token);
        await Task.Delay(150, timeout.Token);
        TrainingEther ether = station.App.Services.GetRequiredService<TrainingEther>();
        ether.Transmit(new("synthetic-correspondent", 14_060_000,
            CWCopilot.Audio.Signal.CwPcmGenerator.Generate("CQ CQ CQ DE XX1TEST XX1TEST K", 20)));
        await preview.Task.WaitAsync(timeout.Token);
        await station.Api.StopAudioMonitorAsync(station.Lease!, timeout.Token);
        await stopped.Task.WaitAsync(timeout.Token);
        await timeout.CancelAsync();
        try { await reader; }
        catch (OperationCanceledException) { }
        Assert.Contains(received, item => item.Type == AgentEventType.CwReceptionUpdated &&
            item.CwReception!.Signals.Any(signal => signal.Envelope?.Length == 10));
        Assert.DoesNotContain(received, item => item.Type == AgentEventType.CwDecoded);
    }

    [Fact]
    public async Task TwoRobotsCompleteAndLogActualTrainingAudioQso()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(170));
        await using Station first = await Station.StartAsync("XX0TEST");
        await using Station second = await Station.StartAsync("XX1TEST", first.Origin);
        System.Collections.Concurrent.ConcurrentQueue<string> receptionTrace = new();
        using CancellationTokenSource receptionCancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        async Task ObserveAsync(AgentApiClient client, string name)
        {
            double? lastTone = null;
            try
            {
                await foreach (AgentEvent item in client.WatchEventsAsync(receptionCancellation.Token))
                {
                    if (item.DecodedCw is { } decoded) receptionTrace.Enqueue($"{item.TimestampUtc:HH:mm:ss.fff} {name}: RX {decoded.Text} ({decoded.Confidence:F2})");
                    else if (item.UncertainCw is { } uncertain) receptionTrace.Enqueue($"{item.TimestampUtc:HH:mm:ss.fff} {name}: uncertain {uncertain.Text} ({uncertain.Confidence:F2})");
                    else if (item.Type is AgentEventType.Warning or AgentEventType.Error or AgentEventType.CwTransmitStarted ||
                        item.Message is "Continuous CW audio monitoring started." or "Continuous CW audio monitoring stopped.")
                        receptionTrace.Enqueue($"{item.TimestampUtc:HH:mm:ss.fff} {name}: {item.Code} {item.Message}");
                    else if (item.CwReception?.SelectedToneFrequencyHz is double tone &&
                        (lastTone is null || Math.Abs(tone - lastTone.Value) >= 10))
                    {
                        lastTone = tone;
                        receptionTrace.Enqueue($"{item.TimestampUtc:HH:mm:ss.fff} {name}: tone {tone:F0}");
                    }
                }
            }
            catch (OperationCanceledException) when (receptionCancellation.IsCancellationRequested) { }
        }
        Task[] observers = [ObserveAsync(first.Api, "caller"), ObserveAsync(second.Api, "peer")];
        CWCopilot.Runtime.Qso.QsoRobotAgentRunner caller = new(first.Api, TimeProvider.System);
        CWCopilot.Runtime.Qso.QsoRobotAgentRunner peer = new(second.Api, TimeProvider.System);
        Task<CWCopilot.Runtime.Qso.QsoRobotAgentRunResult> peerTask = peer.RunAsync(
            new(14_060_000, WordsPerMinute: 24, SessionDurationSeconds: 160,
                ContinueAfterCompletedQso: false), timeout.Token);
        await Task.Delay(500, timeout.Token);
        var callerTask = caller.RunAsync(new(14_060_000, WordsPerMinute: 24,
            SessionDurationSeconds: 160, InitiateCq: true, ListenBeforeTransmitSeconds: 1,
            ContinueAfterCompletedQso: false), timeout.Token);
        var results = await Task.WhenAll(callerTask, peerTask);
        AgentStatusResponse[] completedStatuses = await Task.WhenAll(
            first.Api.GetStatusAsync(timeout.Token), second.Api.GetStatusAsync(timeout.Token));
        Assert.All(completedStatuses, status =>
        {
            Assert.Equal(AgentDeviceConnectionState.Connected, status.Radio.ConnectionState);
            Assert.False(status.Radio.IsTransmitting);
            Assert.Equal(14_060_000, status.Radio.FrequencyHz);
            Assert.Equal("Cw", status.Radio.Mode);
            Assert.Equal(AgentDeviceConnectionState.Connected, status.Audio.ConnectionState);
            Assert.True(status.Audio.IsMonitoring);
            Assert.Equal(AgentActivity.Receiving, status.Activity);
            Assert.Null(status.OperatorLease);
        });
        await receptionCancellation.CancelAsync();
        await Task.WhenAll(observers);
        string trace = string.Join(Environment.NewLine, receptionTrace);
        Assert.All(results, result => Assert.True(result.Completed, result.Outcome + Environment.NewLine + trace +
            Environment.NewLine + string.Join(Environment.NewLine, result.Audit)));
        Assert.Equal(1, (await first.Api.GetLogbookAsync(10, timeout.Token)).TotalCount);
        Assert.Equal(1, (await second.Api.GetLogbookAsync(10, timeout.Token)).TotalCount);
        Assert.All(results.SelectMany(result => result.Audit), item => Assert.True(item.RadioStateRestored));
    }
    [Fact]
    public async Task LongReportAcrossCatBlocksDecodesOnceAfterTransmissionEnds()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(90));
        await using Station first = await Station.StartAsync("XX0TEST");
        await using Station second = await Station.StartAsync("XX1TEST", first.Origin);
        await first.ReceiveAsync(); await second.ReceiveAsync();
        const string text = "XX1TEST DE XX0TEST R UR RST 599 599 BK";
        for (int repetition = 0; repetition < 2; repetition++)
        {
            Task<string> received = ReceiveTextAsync(second.Api, timeout.Token);
            await Task.Delay(150, timeout.Token);
            Task<SendCwResponse> sent = first.Api.SendCwAsync(first.Lease!,
                new(text, 20, 14_060_000, 25, AgentProtocol.ManualCwConfirmation), timeout.Token);
            Assert.Same(sent, await Task.WhenAny(sent, received));
            Assert.True((await sent).RadioStateRestored);
            Assert.Equal(text, await received.WaitAsync(TimeSpan.FromSeconds(8), timeout.Token));
        }
    }
    [Fact]
    public async Task PasswordClientsAuthenticateAndObserverPasswordCannotControl()
    {
        await using Station station = await Station.StartAsync("XX0TEST", password: "Synthetic station password", monitorPassword: "Synthetic observer password");
        using HttpClient controllerHttp = new();
        AgentApiClient controller = new(controllerHttp, station.Origin,
            LaunchAccessSecret.Encode(LaunchAccessMode.Password, "Synthetic station password"));
        Assert.Equal("Robot", (await controller.GetHealthAsync()).AccessRole);
        string lease = (await controller.AcquireLeaseAsync(new("synthetic-operator"))).LeaseToken;
        await controller.ReleaseLeaseAsync(lease);
        using HttpClient monitorHttp = new();
        AgentApiClient monitor = new(monitorHttp, station.Origin,
            LaunchAccessSecret.Encode(LaunchAccessMode.Password, "Synthetic observer password"));
        Assert.Equal("Monitor", (await monitor.GetHealthAsync()).AccessRole);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<HttpRequestException>(() => monitor.StopAsync())).StatusCode);
        using HttpClient wrongHttp = new();
        AgentApiClient wrong = new(wrongHttp, station.Origin,
            LaunchAccessSecret.Encode(LaunchAccessMode.Password, "Synthetic incorrect password"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Assert.ThrowsAsync<HttpRequestException>(() => wrong.GetHealthAsync())).StatusCode);
    }

    [Fact]
    public async Task TwoProductionAgentsExchangeCwThroughAudioAndKeepSeparateLogs()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(120));
        await using Station first = await Station.StartAsync("XX0TEST");
        await using Station second = await Station.StartAsync("XX1TEST", first.Origin);
        Assert.IsType<TrainingRadio>(first.App.Services.GetRequiredService<IIcom7100SessionTransportFactory>());
        Assert.IsType<TrainingRadio>(second.App.Services.GetRequiredService<IAgentAudioSamplerFactory>());
        Assert.True((await first.Api.GetSettingsAsync()).IsTraining);
        Assert.NotEqual((await first.Api.GetSettingsAsync()).ServerId, (await second.Api.GetSettingsAsync()).ServerId);
        await first.ReceiveAsync(); await second.ReceiveAsync();
        Task<string> received = ReceiveTextAsync(second.Api, timeout.Token);
        await Task.Delay(150, timeout.Token);
        SendCwResponse sent = await first.Api.SendCwAsync(first.Lease!, new("CQ DE XX0TEST K", 24, 14_060_000, 25, AgentProtocol.ManualCwConfirmation), timeout.Token);
        Assert.Equal("CQ DE XX0TEST K", await received.WaitAsync(TimeSpan.FromSeconds(12), timeout.Token));
        Assert.False((await first.Api.GetStatusAsync()).Radio.IsTransmitting);
        Task<string> reply = ReceiveTextAsync(first.Api, timeout.Token);
        await Task.Delay(150, timeout.Token);
        await second.Api.SendCwAsync(second.Lease!, new("XX0TEST DE XX1TEST K", 24, 14_060_000, 25, AgentProtocol.ManualCwConfirmation), timeout.Token);
        Assert.Equal("XX0TEST DE XX1TEST K", await reply.WaitAsync(TimeSpan.FromSeconds(12), timeout.Token));
        foreach ((Station sender, Station receiver, string message) in new[]
        {
            (first, second, "XX1TEST UR 599 K"),
            (second, first, "R UR 599 K"),
            (first, second, "TNX QSO 73 SK"),
            (second, first, "73 SK")
        })
        {
            Task<string> decoded = ReceiveTextAsync(receiver.Api, timeout.Token);
            await Task.Delay(150, timeout.Token);
            await sender.Api.SendCwAsync(sender.Lease!, new(message, 24, 14_060_000, 25, AgentProtocol.ManualCwConfirmation), timeout.Token);
            Assert.Equal(message, await decoded.WaitAsync(TimeSpan.FromSeconds(12), timeout.Token));
        }
        await first.Api.AppendQsoLogAsync(first.Lease!, new(DateTimeOffset.UtcNow, "XX1TEST", 14_060_000, "599", "599"));
        await second.Api.AppendQsoLogAsync(second.Lease!, new(DateTimeOffset.UtcNow, "XX0TEST", 14_060_000, "599", "599"));
        Assert.Contains("XX1TEST", await File.ReadAllTextAsync(Path.Combine(first.Root, "logbook", "cwcopilot.adi")), StringComparison.Ordinal);
        Assert.Contains("XX0TEST", await File.ReadAllTextAsync(Path.Combine(second.Root, "logbook", "cwcopilot.adi")), StringComparison.Ordinal);
        Assert.Equal(1, (await first.Api.GetLogbookAsync(10, timeout.Token)).TotalCount);
        Assert.Equal(1, (await second.Api.GetLogbookAsync(10, timeout.Token)).TotalCount);
        _ = sent;
    }

    [Fact]
    public async Task StationIdentityAndLogSurviveServerRestart()
    {
        string root;
        string? identity;
        await using (Station initial = await Station.StartAsync("XX0TEST"))
        {
            initial.PreserveData = true;
            root = initial.Root;
            identity = (await initial.Api.GetSettingsAsync()).ServerId;
            await initial.ReceiveAsync();
            await initial.Api.AppendQsoLogAsync(initial.Lease!, new(DateTimeOffset.UtcNow, "XX1TEST", 14_060_000, "599", "579"));
        }
        await using Station restarted = await Station.StartAsync("XX0TEST", root: root);
        Assert.Equal(identity, (await restarted.Api.GetSettingsAsync()).ServerId);
        Assert.Contains("XX1TEST", await File.ReadAllTextAsync(Path.Combine(root, "logbook", "cwcopilot.adi")), StringComparison.Ordinal);
        await restarted.ReceiveAsync();
        Assert.False((await restarted.Api.GetStatusAsync()).Radio.IsTransmitting);
    }

    [Fact]
    public async Task StopInterruptsTrainingTransmissionAndAudioCanRecoverFromFault()
    {
        await using Station station = await Station.StartAsync("XX0TEST");
        await station.ReceiveAsync();
        Task<SendCwResponse> transmit = station.Api.SendCwAsync(station.Lease!,
            new("CQ CQ CQ DE XX0TEST XX0TEST K", 20, 14_060_000, 25, AgentProtocol.ManualCwConfirmation));
        TrainingEther ether = station.App.Services.GetRequiredService<TrainingEther>();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (ether.Status.ActiveTransmissions == 0) await Task.Delay(20, timeout.Token);
        await station.Api.StopAsync(timeout.Token);
        try { await transmit; }
        catch (HttpRequestException exception) { Assert.NotNull(exception.StatusCode); }
        Assert.Equal(0, ether.Status.ActiveTransmissions);
        Assert.False((await station.Api.GetStatusAsync()).Audio.IsMonitoring);
        Assert.False((await station.Api.GetStatusAsync()).Radio.IsTransmitting);
        await station.ReceiveAsync();
        TrainingRadio radio = station.App.Services.GetRequiredService<TrainingRadio>();
        radio.AudioDisconnected = true;
        while ((await station.Api.GetStatusAsync()).Audio.IsMonitoring) await Task.Delay(20, timeout.Token);
        radio.AudioDisconnected = false;
        await station.Api.StartAudioMonitorAsync(station.Lease!);
        Assert.True((await station.Api.GetStatusAsync()).Audio.IsMonitoring);
    }

    [Fact]
    public async Task ReceiveStartsWithoutControlAndDoesNotRetuneAnActiveOperator()
    {
        await using Station station = await Station.StartAsync("XX0TEST");
        AgentStatusResponse listening = await station.Api.StartReceiveAsync(
            new(14_060_000, AgentRadioMode.Cw));

        Assert.True(listening.Audio.IsMonitoring);
        Assert.Null(listening.OperatorLease);
        Assert.Equal(14_060_000, listening.Radio.FrequencyHz);

        string lease = (await station.Api.AcquireLeaseAsync(new("synthetic-operator", 120)))
            .LeaseToken;
        AgentStatusResponse observed = await station.Api.StartReceiveAsync(
            new(7_030_000, AgentRadioMode.Cw));

        Assert.True(observed.Audio.IsMonitoring);
        Assert.NotNull(observed.OperatorLease);
        Assert.Equal(14_060_000, observed.Radio.FrequencyHz);
        await station.Api.ReleaseLeaseAsync(lease);
    }

    [Fact]
    public async Task FrozenCatStatusDuringTxIsBoundedAndStopConfirmsSafeReceive()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        await using Station station = await Station.StartAsync("XX0TEST");
        await station.ReceiveAsync();
        TrainingRadio radio = station.App.Services.GetRequiredService<TrainingRadio>();
        radio.StallCatDuringTransmitStatus = true;

        Task<SendCwResponse> transmit = station.Api.SendCwAsync(
            station.Lease!,
            new("CQ DE XX0TEST K", 48, 14_060_000, 25, AgentProtocol.ManualCwConfirmation),
            timeout.Token);
        while (!(await station.Api.GetStatusAsync(timeout.Token)).Radio.IsTransmitting)
            await Task.Delay(20, timeout.Token);

        StopResponse stopped = await station.Api.StopAsync(timeout.Token);
        try { await transmit.WaitAsync(timeout.Token); }
        catch (HttpRequestException exception) { Assert.NotNull(exception.StatusCode); }

        Assert.True(stopped.Accepted);
        AgentStatusResponse status = await station.Api.GetStatusAsync(timeout.Token);
        Assert.False(status.Radio.IsTransmitting);
        Assert.NotEqual(AgentActivity.Faulted, status.Activity);
    }

    [Fact]
    public async Task ServerStopsAfterControlIsLostWithoutAnotherClientRequest()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        await using Station station = await Station.StartAsync("XX0TEST");
        await station.ReceiveAsync();
        TrainingRadio radio = station.App.Services.GetRequiredService<TrainingRadio>();
        Task<SendCwResponse> transmit = station.Api.SendCwAsync(station.Lease!,
            new("CQ CQ CQ DE XX0TEST XX0TEST K", 20, 14_060_000, 25, AgentProtocol.ManualCwConfirmation), timeout.Token);
        while (!radio.IsTransmitting) await Task.Delay(20, timeout.Token);

        OperatorLeaseManager leases = station.App.Services.GetRequiredService<OperatorLeaseManager>();
        Assert.True(leases.Release(station.Lease!));
        AgentRuntimeState runtime = station.App.Services.GetRequiredService<AgentRuntimeState>();
        // Клиент больше не посылает команды или статусные запросы: наблюдаем только серверный стенд.
        while (radio.IsTransmitting || runtime.GetSnapshot(null).Audio.IsMonitoring ||
            runtime.GetSnapshot(null).Radio.ConnectionState != AgentDeviceConnectionState.Disconnected)
            await Task.Delay(20, timeout.Token);

        Assert.False(station.App.Services.GetRequiredService<AgentTxSafetyStore>().RequiresRecovery);
        Assert.Equal(AgentRunMode.Manual, runtime.GetSnapshot(null).RunMode);
        try { Assert.False((await transmit.WaitAsync(timeout.Token)).Accepted); }
        catch (HttpRequestException exception) { Assert.NotNull(exception.StatusCode); }
    }

    [Fact]
    public async Task SecondTransmitIsRejectedInsteadOfBeingQueuedBehindTheFirst()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        await using Station station = await Station.StartAsync("XX0TEST");
        await station.ReceiveAsync();
        TrainingRadio radio = station.App.Services.GetRequiredService<TrainingRadio>();
        Task<SendCwResponse> transmit = station.Api.SendCwAsync(station.Lease!,
            new("CQ CQ CQ DE XX0TEST XX0TEST K", 20, 14_060_000, 25, AgentProtocol.ManualCwConfirmation), timeout.Token);
        while (!radio.IsTransmitting) await Task.Delay(20, timeout.Token);
        HttpRequestException rejected = await Assert.ThrowsAsync<HttpRequestException>(() =>
            station.Api.SendCwAsync(station.Lease!, new("E", 48, 14_060_000, 25,
                AgentProtocol.ManualCwConfirmation), timeout.Token));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        await station.Api.StopAsync(timeout.Token);
        try { await transmit.WaitAsync(timeout.Token); }
        catch (HttpRequestException exception) { Assert.NotNull(exception.StatusCode); }
        Assert.False(radio.IsTransmitting);
        Assert.False((await station.Api.GetStatusAsync(timeout.Token)).Radio.IsTransmitting);
    }

    [Fact]
    public async Task StuckTrainingTxNeverReportsSafeUntilReadBackConfirmsRx()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        await using Station station = await Station.StartAsync("XX0TEST");
        await station.ReceiveAsync();
        TrainingRadio radio = station.App.Services.GetRequiredService<TrainingRadio>();
        radio.StuckTransmit = true;

        await Assert.ThrowsAsync<HttpRequestException>(() => station.Api.SendCwAsync(
            station.Lease!,
            new("E", 48, 14_060_000, 25, AgentProtocol.ManualCwConfirmation),
            timeout.Token));

        // Опрос состояния не должен снимать блокировку неподтверждённого RX.
        await station.Api.RefreshRadioAsync(station.Lease!, timeout.Token);
        await Task.Delay(2100, timeout.Token);
        AgentStatusResponse refreshed = await station.Api.GetStatusAsync(timeout.Token);
        Assert.True(radio.IsTransmitting);
        Assert.True(refreshed.Radio.IsTransmitting);
        Assert.Equal(AgentActivity.Faulted, refreshed.Activity);
        await Assert.ThrowsAsync<HttpRequestException>(() => station.Api.SendCwAsync(
            station.Lease!, new("E", 48, 14_060_000, 25, AgentProtocol.ManualCwConfirmation), timeout.Token));
        await Assert.ThrowsAsync<HttpRequestException>(() => station.Api.ConfigureReceiveAsync(
            station.Lease!, new(7_030_000, AgentRadioMode.Cw), timeout.Token));
        Assert.Equal(14_060_000, radio.FrequencyHz);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            await Assert.ThrowsAsync<HttpRequestException>(
                () => station.Api.StopAsync(timeout.Token));
            AgentStatusResponse unsafeStatus = await station.Api.GetStatusAsync(timeout.Token);
            Assert.True(unsafeStatus.Radio.IsTransmitting);
            Assert.Equal(AgentActivity.Faulted, unsafeStatus.Activity);
        }

        radio.StuckTransmit = false;
        StopResponse recovered = await station.Api.StopAsync(timeout.Token);
        Assert.True(recovered.Accepted);
        AgentStatusResponse safeStatus = await station.Api.GetStatusAsync(timeout.Token);
        Assert.False(safeStatus.Radio.IsTransmitting);
        Assert.NotEqual(AgentActivity.Faulted, safeStatus.Activity);
    }

    [Fact]
    public async Task MonitorCredentialCannotStopOrAcquireControl()
    {
        await using Station station = await Station.StartAsync("XX0TEST");
        using HttpClient http = new();
        AgentApiClient monitor = new(http, station.Origin, new string('m', 48));
        Assert.Equal("Monitor", (await monitor.GetHealthAsync()).AccessRole);
        HttpRequestException stop = await Assert.ThrowsAsync<HttpRequestException>(() => monitor.StopAsync());
        Assert.Equal(HttpStatusCode.Forbidden, stop.StatusCode);
        await Assert.ThrowsAsync<HttpRequestException>(() => monitor.AcquireLeaseAsync(new("monitor")));
        await station.ReceiveAsync();
        OperatorActivity activity = new("CQ DE XX0TEST K", "CQ", "", "", "", false, 24);
        using HttpRequestMessage update = new(HttpMethod.Put, new Uri(station.Origin, "/api/v1/operator/activity"))
        { Content = JsonContent.Create(activity) };
        update.Headers.Add(AgentProtocol.AccessTokenHeaderName, Station.Token);
        update.Headers.Add(AgentProtocol.LeaseHeaderName, station.Lease);
        using HttpResponseMessage written = await http.SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, written.StatusCode);
        OperatorActivity? observed = await http.GetFromJsonAsync<OperatorActivity>(new Uri(station.Origin, "/api/v1/operator/activity"));
        Assert.Equal(activity.DraftText, observed?.DraftText);
        using HttpResponseMessage forbidden = await http.PutAsJsonAsync(new Uri(station.Origin, "/api/v1/operator/activity"), activity);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        await station.Api.ReleaseLeaseAsync(station.Lease!);
        Assert.Null(await http.GetFromJsonAsync<OperatorActivity>(new Uri(station.Origin, "/api/v1/operator/activity")));
    }

    private static async Task<string> ReceiveTextAsync(AgentApiClient api, CancellationToken cancellationToken)
    {
        await foreach (AgentEvent item in api.WatchEventsAsync(cancellationToken))
            if (item.DecodedCw is { } decoded) return decoded.Text;
        throw new InvalidOperationException("Поток завершился без декодированного CW.");
    }

    private sealed class Station : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required Uri Origin { get; init; }
        public required string Root { get; init; }
        public required AgentApiClient Api { get; init; }
        public required HttpClient Http { get; init; }
        public required HttpClient Events { get; init; }
        public string? Lease { get; private set; }
        public bool PreserveData { get; set; }
        public const string Token = "synthetic-training-access-code-00000000000000000000";
        public static async Task<Station> StartAsync(string callsign, Uri? room = null, string? root = null, string? password = null, string? monitorPassword = null)
        {
            root ??= Path.Combine(Path.GetTempPath(), "cwcopilot-training-" + Guid.NewGuid().ToString("N"));
            if (!File.Exists(Path.Combine(root, "settings", "operator.json")))
                await new OperatorProfileStore(Path.Combine(root, "settings", "operator.json")).SaveAsync(new(callsign));
            AgentOptions options = new(new("http://127.0.0.1:0"))
            {
                AutomaticTxCapabilityEnabled = true,
                AccessToken = Token,
                RemoteAccessEnabled = true,
                RobotAccessToken = LaunchAccessSecret.Encode(LaunchAccessMode.Password, password),
                MonitorAccessToken = monitorPassword is null ? new string('m', 48) : LaunchAccessSecret.Encode(LaunchAccessMode.Password, monitorPassword)
            };
            WebApplication app = await AgentHostApplication.CreateAsync([], new(root, root, true), options,
                new(Guid.NewGuid().ToString("N"), room ?? new("http://127.0.0.1:1"), Token, room is null));
            await app.StartAsync();
            Uri origin = new(app.Urls.Single());
            HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
            HttpClient events = new() { Timeout = Timeout.InfiniteTimeSpan };
            return new()
            {
                App = app,
                Origin = origin,
                Root = root,
                Http = http,
                Events = events,
                Api = new(http, origin, Token, callsign, events)
            };
        }
        public async Task ReceiveAsync()
        {
            string lease = await GetControlAsync();
            await Api.ConnectRadioAsync(lease);
            await Api.ConfigureReceiveAsync(lease, new(14_060_000, AgentRadioMode.Cw));
            await Api.StartAudioMonitorAsync(lease);
        }
        public async Task<string> GetControlAsync(CancellationToken token = default) =>
            Lease ??= (await Api.AcquireLeaseAsync(new("operator", 120), token)).LeaseToken;
        public async ValueTask DisposeAsync()
        {
            Events.CancelPendingRequests(); Http.CancelPendingRequests();
            await App.StopAsync(); await App.DisposeAsync(); Http.Dispose(); Events.Dispose();
            if (!PreserveData) Directory.Delete(Root, true);
        }
    }
}
