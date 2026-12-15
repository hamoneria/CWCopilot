using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class StationSessionTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ExactlyOneOwnerLogsCompletedExchangeAndLegacyAppendKeepsItsTimestamp(bool robot, bool stationOwnsLog)
    {
        await using Station station = await Station.StartAsync();
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot initial = await station.Client.GetStationSessionAsync();
        await station.Client.UpdateStationSessionAsync(lease.LeaseToken, new(initial.Revision, AgentRunMode.SemiAutomatic));
        StationSessionService service = station.App.Services.GetRequiredService<StationSessionService>();
        AgentEventHub events = station.App.Services.GetRequiredService<AgentEventHub>();
        void Receive(string text) => events.Publish(AgentEventType.CwDecoded, "synthetic log ownership RX", 0,
            new(text, 700, 20, 25, 14_060_000, 0.99));
        async Task ConfirmAsync(StationSessionSnapshot state)
        {
            SendCwRequest request = new(state.DraftText, 20, 14_060_000, 13,
                robot ? AgentProtocol.QsoRobotCwConfirmation : AgentProtocol.ManualCwConfirmation,
                StationOwnsQsoLogging: stationOwnsLog);
            await service.RecordTransmitIntentAsync(request, CancellationToken.None);
            await service.RecordTransmittedAsync(request.Text, request.FrequencyHz);
        }
        Receive("CQ DE XX1TEST K");
        await ConfirmAsync(await WaitForAsync(station.Client, static value => value.Phase == nameof(QsoPhase.AwaitingCallReplyConfirmation)));
        Receive("XX0TEST DE XX1TEST RST 579 BK");
        await ConfirmAsync(await WaitForAsync(station.Client, static value => value.Phase == nameof(QsoPhase.AwaitingExchangeConfirmation)));
        Receive("XX0TEST DE XX1TEST TU 73 SK");
        await ConfirmAsync(await WaitForAsync(station.Client, static value => value.Phase == nameof(QsoPhase.AwaitingClosingConfirmation)));
        StationSessionSnapshot finished = await station.Client.GetStationSessionAsync();
        Assert.Equal(nameof(QsoPhase.Completed), finished.Phase);
        if (stationOwnsLog)
        {
            Assert.True(finished.Logged);
            Assert.Single((await station.Client.GetLogbookAsync()).Entries);
        }
        else
        {
            Assert.False(finished.Logged);
            Assert.Empty((await station.Client.GetLogbookAsync()).Entries);
            DateTimeOffset clientStartedAt = DateTimeOffset.UtcNow.AddMinutes(-2);
            AppendQsoLogRequest append = new(clientStartedAt, "XX1TEST", 14_060_000, "599", "579");
            await station.Client.AppendQsoLogAsync(lease.LeaseToken, append);
            // Повтор HTTP-запроса после потери ответа также не добавляет запись.
            await station.Client.AppendQsoLogAsync(lease.LeaseToken, append);
            await WaitForAsync(station.Client, static value => value.Logged);
            AgentLogbookEntry only = Assert.Single((await station.Client.GetLogbookAsync()).Entries);
            Assert.Equal(clientStartedAt.ToUnixTimeSeconds(), only.StartedAtUtc.ToUnixTimeSeconds());
        }
        using StationSessionStore store = new(new CWCopilotDataPaths(station.Root, station.Root, true).MachineSettingsDirectory);
        StationSessionDocument persisted = (await store.LoadAsync(finished.StationProfileId))!;
        Assert.Equal(stationOwnsLog ? StationQsoLogOwner.StationAssistant : StationQsoLogOwner.TransmittingClient, persisted.LogOwner);
    }
}
