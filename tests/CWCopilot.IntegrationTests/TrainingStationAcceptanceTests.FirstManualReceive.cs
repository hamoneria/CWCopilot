using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CWCopilot.Agent;
using CWCopilot.Agent.Training;
using CWCopilot.Audio.Signal;
using CWCopilot.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class TrainingStationAcceptanceTests
{
    [Fact]
    public async Task FirstManualCqStartsActualPcmAndDecodesReplyWithoutSeparateReceiveCommand()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(25));
        await using Station station = await Station.StartAsync("XX0TEST");
        await using FirstCqTrace trace = new(station.App.Services.GetRequiredService<AgentEventHub>());
        string lease = await station.GetControlAsync(deadline.Token);
        await station.Api.ConnectRadioAsync(lease, deadline.Token);
        Assert.False((await station.Api.GetStatusAsync(deadline.Token)).Audio.IsMonitoring);

        SendCwResponse sent = await station.Api.SendCwAsync(lease,
            new("CQ DE XX0TEST K", 40, 7_030_000, 25, AgentProtocol.ManualCwConfirmation), deadline.Token);
        Assert.True(sent.Accepted);
        Assert.True(sent.RadioStateRestored);
        AgentStatusResponse receiving = await station.Api.GetStatusAsync(deadline.Token);
        Assert.True(receiving.Audio.IsMonitoring);
        Assert.False(receiving.Radio.IsTransmitting);
        Assert.Equal(7_030_000, receiving.Radio.FrequencyHz);
        Assert.Equal("Cw", receiving.Radio.Mode);
        await using var pcm = station.Api.WatchAudioAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);
        Assert.True(await pcm.MoveNextAsync());
        Assert.NotEmpty(pcm.Current.Pcm16);
        Task<string> decoded = ReceiveTextAsync(station.Api, deadline.Token);
        station.App.Services.GetRequiredService<TrainingEther>().Transmit(new("synthetic-answer", 7_030_000,
            CwPcmGenerator.Generate("XX1TEST", 24)));
        Assert.Equal("XX1TEST", await decoded);
        Assert.Single(trace.Events, item => item.Type == AgentEventType.CwTransmitStarted);
        Assert.DoesNotContain(trace.Events, item => item.DecodedCw?.Text.Contains("XX0TEST", StringComparison.Ordinal) == true);
        await station.Api.StopAsync(deadline.Token);
        Assert.Equal(14_060_000, station.App.Services.GetRequiredService<TrainingRadio>().FrequencyHz);
    }

    [Fact]
    public async Task ExistingReceiveFrequencyAndModeSurviveTemporaryManualTransmission()
    {
        await using Station station = await Station.StartAsync("XX0TEST");
        await station.ReceiveAsync();
        await station.Api.ConfigureReceiveAsync(station.Lease!, new(14_060_000, AgentRadioMode.CwReverse, 2, 10));
        SendCwResponse sent = await station.Api.SendCwAsync(station.Lease!,
            new("E", 48, 7_030_000, 25, AgentProtocol.ManualCwConfirmation));
        Assert.True(sent.Accepted);
        AgentStatusResponse restored = await station.Api.GetStatusAsync();
        Assert.True(restored.Audio.IsMonitoring);
        Assert.Equal(14_060_000, restored.Radio.FrequencyHz);
        Assert.Equal("CwReverse", restored.Radio.Mode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstManualCqDoesNotTransmitWhenCatOrReceiveAudioIsUnavailable(bool audioFailure)
    {
        await using Station station = await Station.StartAsync("XX0TEST");
        await using FirstCqTrace trace = new(station.App.Services.GetRequiredService<AgentEventHub>());
        string lease = await station.GetControlAsync();
        StationSessionSnapshot before = await station.Api.GetStationSessionAsync();
        before = await station.Api.UpdateStationSessionAsync(lease,
            new(before.Revision, AgentRunMode.Manual, DraftText: "XX1TEST DE XX0TEST R K"));
        TrainingRadio radio = station.App.Services.GetRequiredService<TrainingRadio>();
        radio.CatDisconnected = !audioFailure;
        radio.AudioDisconnected = audioFailure;
        using HttpRequestMessage request = new(HttpMethod.Post, "api/v1/radio/cw/send")
        { Content = JsonContent.Create(new SendCwRequest("CQ DE XX0TEST K", 40, 7_030_000, 25, AgentProtocol.ManualCwConfirmation)) };
        request.Headers.Add(AgentProtocol.LeaseHeaderName, lease);
        using HttpResponseMessage response = await station.Http.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument rejected = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(AgentProtocol.ReceiveNotReadyErrorCode, rejected.RootElement.GetProperty("code").GetString());
        Assert.Contains("CW не передан", rejected.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
        AgentStatusResponse status = await station.Api.GetStatusAsync();
        Assert.False(status.Audio.IsMonitoring);
        Assert.False(radio.IsTransmitting);
        Assert.DoesNotContain(trace.Events, item => item.Type == AgentEventType.CwTransmitStarted);
        Assert.Equal(0, station.App.Services.GetRequiredService<TrainingEther>().Status.ActiveTransmissions);
        StationSessionSnapshot after = await station.Api.GetStationSessionAsync();
        Assert.Equal(before.History, after.History);
        Assert.Equal(before.Phase, after.Phase);
        Assert.Equal(before.Stage, after.Stage);
        Assert.Equal(before.RunState, after.RunState);
        Assert.Equal(before.ErrorCode, after.ErrorCode);
        Assert.Equal(before.DraftText, after.DraftText);
        Assert.Equal(before.QsoStartedAtUtc, after.QsoStartedAtUtc);
        Assert.Null(after.TransmitStartedAtUtc);
        Assert.Null(after.TransmitText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopOrLostControlDuringFirstCqPreparationNeverTransmitsOrRestartsReceive(bool loseControl)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        await using Station station = await Station.StartAsync("XX0TEST");
        await using FirstCqTrace trace = new(station.App.Services.GetRequiredService<AgentEventHub>());
        string lease = await station.GetControlAsync(deadline.Token);
        TrainingRadio radio = station.App.Services.GetRequiredService<TrainingRadio>();
        radio.CatResponseDelayMilliseconds = 60;
        Task<SendCwResponse> sending = station.Api.SendCwAsync(lease,
            new("CQ DE XX0TEST K", 40, 7_030_000, 25, AgentProtocol.ManualCwConfirmation), deadline.Token);
        await WaitFirstCqStateAsync(station, status => status.Radio.ConnectionState == AgentDeviceConnectionState.Connecting, deadline.Token);
        if (loseControl) await station.Api.ReleaseLeaseAsync(lease, deadline.Token);
        else await station.Api.StopAsync(deadline.Token);
        await Assert.ThrowsAsync<HttpRequestException>(() => sending);
        await Task.Delay(350, deadline.Token);
        Assert.False((await station.Api.GetStatusAsync(deadline.Token)).Audio.IsMonitoring);
        Assert.False(radio.IsTransmitting);
        Assert.DoesNotContain(trace.Events, item => item.Type == AgentEventType.CwTransmitStarted);
    }

    [Fact]
    public async Task StopDuringFirstManualCqLeavesReceiveOffAfterSendReturns()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        await using Station station = await Station.StartAsync("XX0TEST");
        string lease = await station.GetControlAsync(deadline.Token);
        Task<SendCwResponse> sending = station.Api.SendCwAsync(lease,
            new("CQ CQ DE XX0TEST XX0TEST K", 24, 7_030_000, 25, AgentProtocol.ManualCwConfirmation), deadline.Token);
        await WaitFirstCqStateAsync(station, status => status.Radio.IsTransmitting, deadline.Token);
        Assert.True((await station.Api.StopAsync(deadline.Token)).Accepted);
        try { Assert.False((await sending).Accepted); }
        catch (HttpRequestException exception) { Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode); }
        await Task.Delay(350, deadline.Token);
        AgentStatusResponse stopped = await station.Api.GetStatusAsync(deadline.Token);
        Assert.False(stopped.Audio.IsMonitoring);
        Assert.False(stopped.Radio.IsTransmitting);
        Assert.Equal(AgentDeviceConnectionState.Disconnected, stopped.Radio.ConnectionState);
    }

    [Fact]
    public async Task AudioFailureAfterConfirmedTxKeepsSuccessfulSendAndExplainsMissingReceive()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        await using Station station = await Station.StartAsync("XX0TEST");
        await using FirstCqTrace trace = new(station.App.Services.GetRequiredService<AgentEventHub>());
        string lease = await station.GetControlAsync(deadline.Token);
        using HttpRequestMessage request = new(HttpMethod.Post, "api/v1/radio/cw/send")
        { Content = JsonContent.Create(new SendCwRequest("CQ DE XX0TEST K", 40, 7_030_000, 25, AgentProtocol.ManualCwConfirmation)) };
        request.Headers.Add(AgentProtocol.LeaseHeaderName, lease);
        Task<HttpResponseMessage> sending = station.Http.SendAsync(request, deadline.Token);
        await WaitFirstCqStateAsync(station, status => status.Radio.IsTransmitting, deadline.Token);
        station.App.Services.GetRequiredService<TrainingRadio>().AudioDisconnected = true;
        using HttpResponseMessage response = await sending;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument result = JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
        Assert.True(result.RootElement.GetProperty("accepted").GetBoolean());
        Assert.True(result.RootElement.GetProperty("radioStateRestored").GetBoolean());
        Assert.False(result.RootElement.GetProperty("receptionReady").GetBoolean());
        Assert.Contains("Не повторяйте передачу", result.RootElement.GetProperty("receptionWarning").GetString(), StringComparison.Ordinal);
        Assert.Single(trace.Events, item => item.Type == AgentEventType.CwTransmitStarted);
        Assert.False((await station.Api.GetStatusAsync(deadline.Token)).Radio.IsTransmitting);
    }

    private static async Task WaitFirstCqStateAsync(Station station, Func<AgentStatusResponse, bool> condition, CancellationToken token)
    {
        while (!condition(await station.Api.GetStatusAsync(token))) await Task.Delay(20, token);
    }

    private sealed class FirstCqTrace : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _reader;
        public ConcurrentQueue<AgentEvent> Events { get; } = new();
        public FirstCqTrace(AgentEventHub hub) => _reader = ReadAsync(hub);
        private async Task ReadAsync(AgentEventHub hub)
        {
            try { await foreach (AgentEvent item in hub.Subscribe(_stop.Token)) Events.Enqueue(item); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        }
        public async ValueTask DisposeAsync() { await _stop.CancelAsync(); await _reader; _stop.Dispose(); }
    }
}
