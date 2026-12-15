using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class StationSessionTests
{
    [Fact]
    public async Task ServerAiRequestLimitPausesWithoutExtraTransmissionAndKeepsReceiveAndDurableCounter()
    {
        await using Station station = await Station.StartAsync();
        AiProviderSettingsStore settings = new(Path.Combine(new CWCopilotDataPaths(station.Root, station.Root, true)
            .MachineSettingsDirectory, "ai-provider.json"));
        await settings.SaveAsync(new(Enabled: true, PreviewEnabled: true, MaximumRequestsPerSession: 1));
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot before = await station.Client.GetStationSessionAsync();
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(before.Revision, AgentRunMode.AiRobot,
            new(14_060_000, WordsPerMinute: 48), true));
        await WaitForAsync(station.Client, static value => value.Stage == "listening");
        AgentEventHub events = station.App.Services.GetRequiredService<AgentEventHub>();
        events.Publish(AgentEventType.CwDecoded, "synthetic call", 0, new("CQ DE XX1TEST K", 700, 48, 30, 14_060_000));
        await WaitForAsync(station.Client, static value => value.History.Any(item => !item.IsReceived && item.Confirmed) && value.Stage == "listening");
        await Task.Delay(850); // Окончание защитного RX-интервала после подтверждённой виртуальной передачи.
        events.Publish(AgentEventType.CwDecoded, "synthetic reply", 0, new("XX0TEST DE XX1TEST HW COPY BK", 700, 48, 30, 14_060_000));
        StationSessionSnapshot paused = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Equal("ai_request_limit_reached", paused.ErrorCode);
        Assert.Equal(1, paused.AiRequestsUsed);
        Assert.Equal(0, paused.AiRequestsRemaining);
        Assert.Single(paused.History, static item => !item.IsReceived && item.Confirmed);
        AgentStatusResponse status = await station.Client.GetStatusAsync();
        Assert.True(status.Audio.IsMonitoring);
        Assert.False(status.Radio.IsTransmitting);
        Assert.Null(status.OperatorLease);
        using StationSessionStore store = new(new CWCopilotDataPaths(station.Root, station.Root, true).MachineSettingsDirectory);
        StationSessionDocument persisted = (await store.LoadAsync(paused.StationProfileId))!;
        Assert.Equal(1, persisted.Snapshot.AiRequestsUsed);
        Assert.Equal(0, persisted.Snapshot.AiRequestsRemaining);
        Assert.Contains(persisted.Snapshot.Decisions!, static item => item.Code == "ai_request_limit_reached");
    }

    [Fact]
    public async Task FormalAiStyleUsesQsoTemplatesWithoutKeyOrSendingTextToProvider()
    {
        await using Station station = await Station.StartAsync();
        AiProviderSettingsStore settings = new(Path.Combine(new CWCopilotDataPaths(station.Root, station.Root, true)
            .MachineSettingsDirectory, "ai-provider.json"));
        await settings.SaveAsync(new(Enabled: true, ProviderId: "openai", ConversationStyle: "formal"));
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot before = await station.Client.GetStationSessionAsync();
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(before.Revision, AgentRunMode.AiRobot,
            new(14_060_000, WordsPerMinute: 48), true));
        await WaitForAsync(station.Client, static value => value.Stage == "listening");
        station.App.Services.GetRequiredService<AgentEventHub>().Publish(AgentEventType.CwDecoded,
            "synthetic formal CQ", 0, new("CQ DE XX1TEST K", 700, 48, 30, 14_060_000));
        await WaitForAsync(station.Client, static value => value.TransmitStartedAtUtc is not null);
        await station.Client.PauseStationSessionAsync(new());
        StationSessionSnapshot paused = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Equal("formal", paused.AiConversationStyle);
        Assert.Equal(0, paused.AiRequestsUsed);
        Assert.Null(paused.AiRequestsRemaining);
        Assert.Equal("XX1TEST DE XX0TEST XX0TEST K", Assert.Single(paused.History, static item => !item.IsReceived && item.Confirmed).Text);
        Assert.True((await station.Client.GetStatusAsync()).Audio.IsMonitoring);
    }
}
