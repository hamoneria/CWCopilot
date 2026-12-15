using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class StationSessionTests
{
    [Fact]
    public async Task AiMessageLimitIsSharedAcrossWindowsEvenWhenTotalTransmitBudgetIsHigher()
    {
        ShiftedClock clock = new(new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero));
        await using Station station = await Station.StartAsync(clock: clock);
        await EnableOfflineAiAsync(station);
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot original = await station.Client.GetStationSessionAsync();
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(original.Revision, AgentRunMode.AiRobot,
            new(14_060_000, WordsPerMinute: 48, SessionDurationSeconds: 300, MaximumAiMessages: 2,
                MaximumTotalTransmissions: 10, Schedule: new("UTC", [new(127, 720, 721), new(127, 722, 723)])), true));
        await WaitForAsync(station.Client, static value => value.Stage == "listening" && value.RunState == StationSessionRunState.Running);
        AgentEventHub hub = station.App.Services.GetRequiredService<AgentEventHub>();
        hub.Publish(AgentEventType.CwDecoded, "synthetic first window CQ", 0, new("CQ DE XX1TEST K", 700, 48, 30, 14_060_000));
        await WaitForAsync(station.Client, static value => value.History.Count(item => !item.IsReceived && item.Confirmed) == 1 && value.Stage == "listening");
        clock.Advance(TimeSpan.FromSeconds(61));
        await WaitForAsync(station.Client, static value => value.Stage == "schedule_waiting");
        clock.Advance(TimeSpan.FromSeconds(61));
        await WaitForAsync(station.Client, static value => value.Stage == "listening");
        hub.Publish(AgentEventType.CwDecoded, "synthetic second window CQ", 0, new("CQ DE XX2TEST K", 700, 48, 30, 14_060_000));
        StationSessionSnapshot ended = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Equal("message_limit_reached", ended.Stage);
        Assert.Equal(2, ended.AutomaticTransmitAttempts);
        Assert.Equal(2, ended.History.Count(static item => !item.IsReceived && item.Confirmed));
        Assert.Contains(ended.Decisions!, static item => item.Code == "message_limit_reached");
        AgentStatusResponse status = await station.Client.GetStatusAsync();
        Assert.True(status.Audio.IsMonitoring);
        Assert.False(status.Radio.IsTransmitting);
        Assert.Null(status.OperatorLease);
    }

    [Theory]
    [InlineData(AgentRunMode.QsoRobot)]
    [InlineData(AgentRunMode.AiRobot)]
    public async Task TotalTransmitBudgetIsSharedAcrossScheduledWindows(AgentRunMode mode)
    {
        ShiftedClock clock = new(new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero));
        await using Station station = await Station.StartAsync(clock: clock);
        if (mode == AgentRunMode.AiRobot) await EnableOfflineAiAsync(station);
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot original = await station.Client.GetStationSessionAsync();
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(original.Revision, mode,
            new(14_060_000, WordsPerMinute: 48, SessionDurationSeconds: 300, InitiateCq: true, ListenBeforeTransmitSeconds: 0,
                ReplyWaitSeconds: 120, MaximumTotalTransmissions: 1,
                Schedule: new("UTC", [new(127, 720, 721), new(127, 722, 723)])), true));
        await WaitForAsync(station.Client, static value => value.History.Any(item => !item.IsReceived && item.Confirmed));
        clock.Advance(TimeSpan.FromSeconds(61));
        StationSessionSnapshot waiting = await WaitForAsync(station.Client, static value => value.Stage == "schedule_waiting");
        Assert.Equal(1, waiting.AutomaticTransmitAttempts);
        clock.Advance(TimeSpan.FromSeconds(61));
        StationSessionSnapshot ended = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Equal("transmission_limit_reached", ended.Stage);
        Assert.Equal(1, ended.AutomaticTransmitAttempts);
        Assert.Single(ended.History, static item => !item.IsReceived && item.Confirmed);
        Assert.False((await station.Client.GetStatusAsync()).Radio.IsTransmitting);
    }

    [Fact]
    public async Task AiPrioritySelectionKeepsFormalStateWithSelectedCorrespondentAfterConfirmedReply()
    {
        await using Station station = await Station.StartAsync();
        await EnableOfflineAiAsync(station);
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot original = await station.Client.GetStationSessionAsync();
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(original.Revision, AgentRunMode.AiRobot,
            new(14_060_000, WordsPerMinute: 48, Correspondents: new(["XX2TEST"], [])), true));
        await WaitForAsync(station.Client, static value => value.Stage == "listening");
        AgentEventHub hub = station.App.Services.GetRequiredService<AgentEventHub>();
        hub.Publish(AgentEventType.CwDecoded, "synthetic lower priority CQ", 0, new("CQ DE XX1TEST K", 700, 48, 30, 14_060_000));
        hub.Publish(AgentEventType.CwDecoded, "synthetic higher priority CQ", 0, new("CQ DE XX2TEST K", 700, 48, 30, 14_060_000));
        await WaitForAsync(station.Client, static value => value.TransmitStartedAtUtc is not null);
        await station.Client.PauseStationSessionAsync(new());
        StationSessionSnapshot paused = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Equal("XX2TEST", paused.RemoteCallsign);
        StationSessionExchange sent = Assert.Single(paused.History, static item => !item.IsReceived && item.Confirmed);
        Assert.Contains("XX2TEST", sent.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("XX1TEST", sent.Text, StringComparison.Ordinal);
        Assert.Contains(paused.Decisions!, static item => item.Code == "correspondent_selected" && item.Callsign == "XX2TEST");
    }

    private static Task EnableOfflineAiAsync(Station station) => new AiProviderSettingsStore(
        Path.Combine(new CWCopilotDataPaths(station.Root, station.Root, true).MachineSettingsDirectory, "ai-provider.json"))
        .SaveAsync(new() { Enabled = true, PreviewEnabled = true });
}
