using CWCopilot.Agent;
using CWCopilot.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class StationSessionTests
{
    [Fact]
    public async Task SwitchingFromManualWithEmptyDraftOffersPendingSemiAutomaticReply()
    {
        await using Station station = await Station.StartAsync();
        station.App.Services.GetRequiredService<AgentEventHub>().Publish(AgentEventType.CwDecoded,
            "synthetic CQ", 0, new("CQ DE XX1TEST K", 700, 20, 25, 14_060_000, 0.99));
        StationSessionSnapshot received = await WaitForAsync(station.Client,
            static value => value.Phase == "AwaitingCallReplyConfirmation");
        Assert.Equal(AgentRunMode.Manual, received.Mode);
        Assert.Empty(received.DraftText);
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot semi = await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(received.Revision, AgentRunMode.SemiAutomatic));
        Assert.Equal("XX1TEST DE XX0TEST XX0TEST K", semi.DraftText);
        Assert.Equal("ready_to_send", semi.Stage);
        Assert.Null(semi.TransmitText);
    }

    [Fact]
    public async Task EditedUnstructuredSemiAutomaticTextKeepsDraftAndDoesNotPretendFormalStepWasSent()
    {
        await using Station station = await Station.StartAsync();
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot before = await station.Client.GetStationSessionAsync();
        StationSessionSnapshot prepared = await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(before.Revision, AgentRunMode.SemiAutomatic, PrepareCq: true));
        const string edited = "XX0TEST K";
        StationSessionSnapshot editedState = await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(prepared.Revision, AgentRunMode.SemiAutomatic, DraftText: edited));
        StationSessionSnapshot switched = await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(editedState.Revision, AgentRunMode.Manual));
        Assert.Equal(edited, switched.DraftText);
        await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(switched.Revision, AgentRunMode.SemiAutomatic));
        StationSessionService service = station.App.Services.GetRequiredService<StationSessionService>();
        await service.RecordTransmitIntentAsync(new(edited, 20, 14_060_000, AgentProtocol.DefaultRfPowerLevel, Confirmation: AgentProtocol.ManualCwConfirmation,
            StationOwnsQsoLogging: true), CancellationToken.None);
        await service.RecordTransmittedAsync(edited, 14_060_000);
        StationSessionSnapshot sent = await station.Client.GetStationSessionAsync();
        Assert.Equal(edited, sent.DraftText);
        Assert.Equal("manual_text_sent", sent.Stage);
        Assert.Equal("AwaitingCqTransmissionConfirmation", sent.Phase);
        Assert.Null(sent.TransmitText);
        Assert.Null(sent.TransmitStartedAtUtc);
        Assert.True(Assert.Single(sent.History).Confirmed);
        Assert.False(sent.Logged);
        Assert.Contains("возврат в приём подтверждён", sent.StageDetail!, StringComparison.Ordinal);
        station.App.Services.GetRequiredService<AgentEventHub>().Publish(AgentEventType.CwDecoded,
            "synthetic unrelated call", 0, new("CQ DE XX2TEST K", 700, 20, 25, 14_060_000));
        StationSessionSnapshot received = await WaitForAsync(station.Client, static value => value.History.Count == 2);
        Assert.Equal(edited, received.DraftText);
    }

    [Fact]
    public async Task ConfirmingTransmissionDoesNotOverwriteDraftEditedWhileRadioWasSending()
    {
        await using Station station = await Station.StartAsync();
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionService service = station.App.Services.GetRequiredService<StationSessionService>();
        await service.RecordTransmitIntentAsync("XX0TEST K", 14_060_000, CancellationToken.None);
        StationSessionSnapshot transmitting = await station.Client.GetStationSessionAsync();
        StationSessionSnapshot edited = await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(transmitting.Revision, AgentRunMode.Manual, DraftText: "NEXT TEST BK"));
        Assert.Equal("transmitting", edited.Stage);
        await service.RecordTransmittedAsync("XX0TEST K", 14_060_000);
        StationSessionSnapshot sent = await station.Client.GetStationSessionAsync();
        Assert.Equal("NEXT TEST BK", sent.DraftText);
        Assert.Equal("XX0TEST K", Assert.Single(sent.History).Text);
        Assert.True(sent.History[0].Confirmed);
    }
}
