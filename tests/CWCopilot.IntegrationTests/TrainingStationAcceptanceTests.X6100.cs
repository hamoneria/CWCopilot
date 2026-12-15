using System.Net;
using CWCopilot.Agent;
using CWCopilot.Agent.Training;
using CWCopilot.Contracts;
using CWCopilot.Domain.Transmission;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class TrainingStationAcceptanceTests
{
    [Fact]
    public async Task X6100TransmitsDecodableUsbCwAndRestoresTheOriginalReceiver()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(40));
        CancellationToken token = deadline.Token;
        await using Station sender = await Station.StartAsync("XX0TEST");
        await using Station listener = await Station.StartAsync("XX1TEST", sender.Origin);
        await SelectX6100Async(sender, token);
        await sender.ReceiveAsync();
        await listener.ReceiveAsync();
        Assert.IsType<TrainingRadio>(sender.App.Services.GetRequiredService<ICwAudioOutput>());
        await sender.Api.ConfigureReceiveAsync(sender.Lease!, new(7_030_000, AgentRadioMode.CwReverse, 2, 13), token);
        Task<string> decoded = ReceiveTextAsync(listener.Api, token);
        const string message = "CQ DE XX0TEST K";
        Task<SendCwResponse> transmission = sender.Api.SendCwAsync(sender.Lease!,
            new(message, 24, 14_060_000, 25, AgentProtocol.ManualCwConfirmation), token);
        TrainingRadio radio = sender.App.Services.GetRequiredService<TrainingRadio>();
        TrainingEther ether = sender.App.Services.GetRequiredService<TrainingEther>();
        while (ether.Status.ActiveTransmissions == 0) await Task.Delay(20, token);
        Assert.True(radio.IsTransmitting);
        Assert.Equal(14_059_300, radio.FrequencyHz);
        SendCwResponse sent = await transmission;
        Assert.True(sent.Accepted);
        Assert.True(sent.RadioStateRestored);
        Assert.Equal(message, await decoded);
        AgentStatusResponse status = await sender.Api.GetStatusAsync(token);
        Assert.False(radio.IsTransmitting);
        Assert.Equal(7_030_000, radio.FrequencyHz);
        Assert.Equal("CwReverse", status.Radio.Mode);
        Assert.True(status.Audio.IsMonitoring);

        QsoRobotArmStatus armed = await sender.Api.ArmQsoRobotAsync(sender.Lease!,
            new(AgentProtocol.QsoRobotArmConfirmation, 14_060_000, 13, 24, 30, 2), token);
        Assert.True(armed.IsArmed);
        SendCwResponse robot = await sender.Api.SendQsoRobotCwAsync(sender.Lease!,
            new("73", 24, 14_060_000, 13, AgentProtocol.QsoRobotCwConfirmation), token);
        Assert.True(robot.Accepted && robot.RadioStateRestored);
        Assert.False(radio.IsTransmitting);
        Assert.Equal(7_030_000, radio.FrequencyHz);
    }

    [Fact]
    public async Task X6100StopCutsOffUsbPlaybackWhileTheClientIsIdle()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        await using Station station = await Station.StartAsync("XX0TEST");
        await SelectX6100Async(station, timeout.Token);
        await station.ReceiveAsync();
        TrainingEther ether = station.App.Services.GetRequiredService<TrainingEther>();
        TrainingRadio radio = station.App.Services.GetRequiredService<TrainingRadio>();
        Task<SendCwResponse> send = station.Api.SendCwAsync(station.Lease!,
            new("CQ CQ CQ DE XX0TEST XX0TEST K", 20, 14_060_000, 25, AgentProtocol.ManualCwConfirmation), timeout.Token);
        while (ether.Status.ActiveTransmissions == 0) await Task.Delay(20, timeout.Token);
        StopResponse stop = await station.Api.StopAsync(timeout.Token);
        Assert.True(stop.Accepted);
        Assert.False((await send).Accepted);
        Assert.False(radio.IsTransmitting);
        Assert.Equal(0, ether.Status.ActiveTransmissions);
        Assert.False((await station.Api.GetStatusAsync(timeout.Token)).Radio.IsTransmitting);
    }

    [Fact]
    public async Task X6100RequiresPhysicalRxBeforeRestoringOrAllowingAnotherTransmission()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        await using Station station = await Station.StartAsync("XX0TEST");
        await SelectX6100Async(station, timeout.Token);
        await station.ReceiveAsync();
        TrainingRadio radio = station.App.Services.GetRequiredService<TrainingRadio>();
        radio.StuckTransmit = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => station.Api.SendCwAsync(station.Lease!,
            new("E", 40, 7_030_000, 13, AgentProtocol.ManualCwConfirmation), timeout.Token));
        Assert.True(radio.IsTransmitting);
        Assert.Equal(7_029_300, radio.FrequencyHz);
        Assert.True(station.App.Services.GetRequiredService<AgentTxSafetyStore>().RequiresRecovery);
        await Assert.ThrowsAsync<HttpRequestException>(() => station.Api.StopAsync(timeout.Token));
        Assert.True((await station.Api.GetStatusAsync(timeout.Token)).Radio.IsTransmitting);
        await Assert.ThrowsAsync<HttpRequestException>(() => station.Api.ConfigureReceiveAsync(station.Lease!,
            new(14_060_000, AgentRadioMode.Cw), timeout.Token));
        Assert.Equal(7_029_300, radio.FrequencyHz);
        radio.StuckTransmit = false;
        Assert.True((await station.Api.StopAsync(timeout.Token)).Accepted);
        Assert.False(radio.IsTransmitting);
        Assert.False(station.App.Services.GetRequiredService<AgentTxSafetyStore>().RequiresRecovery);
    }

    [Fact]
    public async Task X6100OutputChoiceSurvivesOldClientsAndExplicitReceiveOnlySurvivesRestart()
    {
        string root;
        await using (Station station = await Station.StartAsync("XX0TEST"))
        {
            root = station.Root;
            string lease = await SelectX6100Async(station, CancellationToken.None);
            AgentHardwareDiscoveryResponse discovery = await station.Api.GetHardwareDiscoveryAsync();
            string output = Assert.Single(discovery.CwAudioOutputs!).Id;
            string input = Assert.Single(discovery.AudioInputs).Id;
            string port = Assert.Single(discovery.SerialPorts);
            Assert.NotEqual(input, output);
            await station.Api.UpdateHardwareProfileAsync(lease, new(port, 19_200, input, output, 35));
            await station.Api.UpdateHardwareProfileAsync(lease, new(port, 19_200, input));
            discovery = await station.Api.GetHardwareDiscoveryAsync();
            Assert.Equal(output, discovery.SavedCwAudioOutputId);
            Assert.Equal(35, discovery.SavedCwAudioOutputLevelPercent);
            Assert.Equal(HttpStatusCode.BadRequest, (await Assert.ThrowsAsync<HttpRequestException>(() =>
                station.Api.UpdateHardwareProfileAsync(lease, new(port, 19_200, input, input, 35)))).StatusCode);
            await station.Api.UpdateHardwareProfileAsync(lease, new(port, 19_200, input, string.Empty));
            Assert.False((await station.Api.GetQsoRobotArmStatusAsync()).CapabilityEnabled);
            station.PreserveData = true;
        }
        await using Station restarted = await Station.StartAsync("XX0TEST", root: root);
        Assert.Equal(AgentStationProfileStore.XieguX6100ModelId, (await restarted.Api.GetSettingsAsync()).RadioModelId);
        Assert.Null((await restarted.Api.GetHardwareDiscoveryAsync()).SavedCwAudioOutputId);
        await restarted.ReceiveAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => restarted.Api.SendCwAsync(restarted.Lease!,
            new("E", 40, 14_060_000, 13, AgentProtocol.ManualCwConfirmation)));
        Assert.False(restarted.App.Services.GetRequiredService<TrainingRadio>().IsTransmitting);
        Assert.True((await restarted.Api.GetStatusAsync()).Audio.IsMonitoring);
    }

    private static async Task<string> SelectX6100Async(Station station, CancellationToken token)
    {
        string lease = await station.GetControlAsync(token);
        AgentStationProfilesResponse profiles = await station.Api.GetStationProfilesAsync(token);
        await station.Api.UpdateStationProfileAsync(lease, profiles.ActiveProfileId,
            new("Учебный X6100", AgentStationProfileStore.XieguX6100ModelId), token);
        return lease;
    }
}
