using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.SimulatorHost;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using ClientScenarioKind = CWCopilot.Agent.Client.SimulationScenarioKind;

namespace CWCopilot.IntegrationTests;

public sealed class SimulatorHostTests
{
    [Fact]
    public void SyntheticVisualizationIsDeterministicAndPlacesToneAtAudioOffset()
    {
        AgentAudioVisualizationFrame first =
            SyntheticAudioVisualization.Create(
                frameSequence: 42,
                signalActive: true,
                signalEnvelope: 1,
                toneFrequencyHz: 700,
                collision: false);
        AgentAudioVisualizationFrame repeated =
            SyntheticAudioVisualization.Create(
                frameSequence: 42,
                signalActive: true,
                signalEnvelope: 1,
                toneFrequencyHz: 700,
                collision: false);
        AgentAudioVisualizationFrame idle =
            SyntheticAudioVisualization.Create(
                frameSequence: 43,
                signalActive: false,
                signalEnvelope: 0,
                toneFrequencyHz: 700,
                collision: false);

        Assert.Equal(first.RmsDbfs, repeated.RmsDbfs);
        Assert.Equal(first.PeakDbfs, repeated.PeakDbfs);
        Assert.Equal(first.SpectrumDbfs, repeated.SpectrumDbfs);
        Assert.Equal(96, first.SpectrumDbfs.Length);
        Assert.True(first.RmsDbfs > idle.RmsDbfs + 20);
        Assert.True(first.PeakDbfs > idle.PeakDbfs + 20);
        int strongestBin = Array.IndexOf(
            first.SpectrumDbfs,
            first.SpectrumDbfs.Max());
        double strongestFrequency =
            first.MinimumFrequencyHz +
            ((first.MaximumFrequencyHz - first.MinimumFrequencyHz) *
             strongestBin /
             (first.SpectrumDbfs.Length - 1d));
        Assert.InRange(strongestFrequency, 690, 710);
        Assert.NotEqual(
            idle.SpectrumDbfs[10],
            SyntheticAudioVisualization.Create(
                frameSequence: 44,
                signalActive: false,
                signalEnvelope: 0,
                toneFrequencyHz: 700,
                collision: false).SpectrumDbfs[10]);
    }

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    [Fact]
    public void DefaultOptionsSupportPromptFreeRemoteLaunch()
    {
        SimulatorHostOptions options = SimulatorHostOptions.Parse([]);

        Assert.True(options.AllowLan);
        Assert.Equal(7330, options.ListenUri.Port);
        Assert.Equal("0.0.0.0", options.ListenUri.Host);
    }

    [Fact]
    public void ExplicitHostAndLanListenerAreValidated()
    {
        SimulatorHostOptions loopback = SimulatorHostOptions.Parse(
            ["--host", "127.0.0.1", "--port", "7432"]);
        SimulatorHostOptions loopbackSwitch = SimulatorHostOptions.Parse(
            ["--loopback"]);
        SimulatorHostOptions lan = SimulatorHostOptions.Parse(
            [
                "--allow-lan",
                "--host=0.0.0.0",
                "--port=7433",
                "--parent-pid=1234"
            ]);

        Assert.False(loopback.AllowLan);
        Assert.False(loopbackSwitch.AllowLan);
        Assert.Equal(7432, loopback.ListenUri.Port);
        Assert.True(lan.AllowLan);
        Assert.Equal("0.0.0.0", lan.ListenUri.Host);
        Assert.Equal(1234, lan.ParentProcessId);
        Assert.True(SimulatorHostOptions.Parse(
            ["--host", "192.0.2.10"]).AllowLan);
    }

    [Fact]
    public void ProjectHasNoHardwareOrProductionAgentReference()
    {
        string projectPath = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "CWCopilot.SimulatorHost",
            "CWCopilot.SimulatorHost.csproj");
        string project = File.ReadAllText(projectPath);

        Assert.Contains("CWCopilot.Contracts", project, StringComparison.Ordinal);
        Assert.Contains("CWCopilot.Domain", project, StringComparison.Ordinal);
        Assert.DoesNotContain("CWCopilot.Agent", project, StringComparison.Ordinal);
        Assert.DoesNotContain("CWCopilot.Radio", project, StringComparison.Ordinal);
        Assert.DoesNotContain("CWCopilot.Audio", project, StringComparison.Ordinal);
        Assert.DoesNotContain("CWCopilot.Storage", project, StringComparison.Ordinal);
        Assert.Contains(
            "<AssemblyName>CWCopilot.Simulator</AssemblyName>",
            project,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task HttpAgentV1SupportsDesktopControlLifecycle()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        IAgentApiClient agent = simulator.Agent;

        AgentHealthResponse health = await agent.GetHealthAsync();
        Assert.Equal(AgentProtocol.Version, health.ProtocolVersion);
        Assert.Contains(AgentCapability.Simulation, health.Capabilities ?? []);
        Assert.Equal("SIMULATION", health.Status);

        AgentStatusResponse initial = await agent.GetStatusAsync();
        Assert.False(initial.Radio.IsTransmitting);
        Assert.Equal("SIMULATION", initial.Radio.Model);
        Assert.Equal(AgentActivity.Receiving, initial.Activity);

        AgentSettingsResponse settings = await agent.GetSettingsAsync();
        Assert.Equal("XX0TEST", settings.Operator?.Callsign);
        Assert.Null(settings.Hardware.PortName);
        Assert.True(settings.Hardware.SupportsHumanizedCwTiming);
        Assert.Single((await agent.GetStationProfilesAsync()).Profiles);
        Assert.Empty((await agent.GetHardwareDiscoveryAsync()).SerialPorts);
        Assert.Empty((await agent.GetDiagnosticsAsync()).Files);

        OperatorLeaseResponse lease = await agent.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("integration-test", 30));
        Assert.Equal("integration-test", lease.ClientName);
        Assert.Equal(
            "integration-test",
            (await agent.GetStatusAsync()).OperatorLease?.ClientName);

        AgentStatusResponse configured = await agent.ConfigureReceiveAsync(
            lease.LeaseToken,
            new ConfigureReceiveRequest(14_050_000, AgentRadioMode.Cw));
        Assert.Equal(14_050_000, configured.Radio.FrequencyHz);

        Assert.False((await agent.StopAudioMonitorAsync(lease.LeaseToken))
            .Audio.IsMonitoring);
        Assert.True((await agent.StartAudioMonitorAsync(lease.LeaseToken))
            .Audio.IsMonitoring);

        await simulator.Control.SetTimeScaleAsync(100);
        SendCwResponse manual = await agent.SendCwAsync(
            lease.LeaseToken,
            new SendCwRequest(
                "VVV DE XX0TEST",
                18,
                14_050_000,
                13,
                AgentProtocol.ManualCwConfirmation,
                HumanizedTiming: true,
                TimingSeed: 42));
        Assert.True(manual.Accepted);
        Assert.True(manual.RadioStateRestored);
        Assert.False((await agent.GetStatusAsync()).Radio.IsTransmitting);

        QsoRobotArmStatus armed = await agent.ArmQsoRobotAsync(
            lease.LeaseToken,
            new QsoRobotArmRequest(
                AgentProtocol.QsoRobotArmConfirmation,
                14_050_000,
                13,
                18,
                DurationSeconds: 30,
                MaximumMessages: 1));
        Assert.True(armed.IsArmed);
        SendCwResponse robot = await agent.SendQsoRobotCwAsync(
            lease.LeaseToken,
            new SendCwRequest(
                "CQ DE XX0TEST",
                18,
                14_050_000,
                13,
                AgentProtocol.QsoRobotCwConfirmation,
                HumanizedTiming: true,
                TimingSeed: 84));
        Assert.True(robot.Accepted);
        Assert.False((await agent.GetQsoRobotArmStatusAsync()).IsArmed);

        AgentLogbookEntry logged = await agent.AppendQsoLogAsync(
            lease.LeaseToken,
            new AppendQsoLogRequest(
                DateTimeOffset.UtcNow,
                "XX1TEST",
                14_050_000,
                "599",
                "579"));
        Assert.Equal("XX1TEST", logged.Callsign);
        Assert.Single((await agent.GetLogbookAsync()).Entries);

        StopResponse stopped = await agent.StopAsync();
        Assert.True(stopped.Accepted);
        await agent.ReleaseLeaseAsync(lease.LeaseToken);
        Assert.Null((await agent.GetStatusAsync()).OperatorLease);
    }

    [Fact]
    public async Task WorkedBeforeEndpointUsesBandHistoryAndAtomicReservation()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        IAgentApiClient agent = simulator.Agent;
        OperatorLeaseResponse lease = await agent.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("worked-before-test", 30));
        await agent.AppendQsoLogAsync(
            lease.LeaseToken,
            new AppendQsoLogRequest(
                DateTimeOffset.UtcNow,
                "XX1TEST/P",
                14_060_000,
                "599",
                "579"));

        WorkedBeforeResponse sameBand = await agent.CheckWorkedBeforeAsync(
            new CheckWorkedBeforeRequest("XX1TEST", 14_050_000),
            lease.LeaseToken);
        WorkedBeforeResponse otherBand = await agent.CheckWorkedBeforeAsync(
            new CheckWorkedBeforeRequest(
                "XX1TEST",
                7_030_000,
                SessionId: "session-a",
                Reserve: true,
                ReservationSeconds: 120),
            lease.LeaseToken);
        WorkedBeforeResponse concurrent = await agent.CheckWorkedBeforeAsync(
            new CheckWorkedBeforeRequest(
                "XX1TEST/MM",
                7_040_000,
                SessionId: "session-b",
                Reserve: true,
                ReservationSeconds: 120),
            lease.LeaseToken);

        Assert.Equal(
            WorkedBeforeDecision.WorkedThisBandWithinWindow,
            sameBand.Decision);
        Assert.False(sameBand.AutomaticReplyAllowed);
        Assert.Equal(
            WorkedBeforeDecision.WorkedOtherBandWithinWindow,
            otherBand.Decision);
        Assert.True(otherBand.Reserved);
        Assert.Equal(
            WorkedBeforeDecision.ReservedByAnotherSession,
            concurrent.Decision);
        Assert.False(concurrent.AutomaticReplyAllowed);

        await agent.StopAsync();
        WorkedBeforeResponse afterStop = await agent.CheckWorkedBeforeAsync(
            new CheckWorkedBeforeRequest(
                "XX1TEST",
                7_040_000,
                SessionId: "session-b",
                ReservationAction: WorkedReservationAction.Acquire),
            lease.LeaseToken);
        Assert.True(afterStop.AutomaticReplyAllowed);
        Assert.True(afterStop.Reserved);
    }

    [Fact]
    public async Task LeaseHandoffTransfersExclusiveControl()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        OperatorLeaseResponse owner = await simulator.Agent.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("owner", 30));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            simulator.Agent.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest("contender", 30)));

        OperatorHandoffTicket ticket = await simulator.Agent
            .RequestOperatorHandoffAsync(
                new RequestOperatorHandoffRequest("contender", 120));
        OperatorHandoffSummary approved = await simulator.Agent
            .ApproveOperatorHandoffAsync(
                owner.LeaseToken,
                new ResolveOperatorHandoffRequest(ticket.Handoff.RequestId));
        Assert.Equal(OperatorHandoffState.Approved, approved.State);

        OperatorHandoffClaimResponse claim = await simulator.Agent
            .ClaimOperatorHandoffAsync(ticket.ClaimToken);
        Assert.Equal(OperatorHandoffState.Approved, claim.State);
        Assert.Equal("contender", claim.Lease?.ClientName);
        Assert.NotEqual(owner.LeaseToken, claim.Lease?.LeaseToken);
    }

    [Fact]
    public async Task SettingsStationAndLeaseRoutesHaveAgentClientParity()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        OperatorLeaseResponse lease = await simulator.Agent.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("parity-test", 30));
        OperatorLeaseResponse renewed = await simulator.Agent.RenewLeaseAsync(
            lease.LeaseToken,
            new RenewOperatorLeaseRequest(60));
        Assert.True(renewed.ExpiresAtUtc > lease.ExpiresAtUtc);

        AgentOperatorProfile operatorProfile = await simulator.Agent
            .UpdateOperatorProfileAsync(
                lease.LeaseToken,
                new UpdateOperatorProfileRequest(
                    "XX0TEST",
                    "Synthetic Operator",
                    "Test QTH"));
        Assert.Equal("XX0TEST", operatorProfile.Callsign);

        AgentHardwareSettings bands = await simulator.Agent
            .UpdateTransmitBandsAsync(
                lease.LeaseToken,
                new UpdateTransmitBandsRequest(
                    ["40m", "20m"],
                    [
                        new AgentTransmitBandPowerLimit("40m", 13),
                        new AgentTransmitBandPowerLimit("20m", 10)
                    ]));
        Assert.Equal(2, bands.AllowedTransmitBands?.Count);
        AgentHardwareSettings hardware = await simulator.Agent
            .UpdateHardwareProfileAsync(
                lease.LeaseToken,
                new UpdateHardwareProfileRequest(
                    "SYNTHETIC",
                    19_200,
                    "synthetic-input"));
        Assert.Null(hardware.PortName);

        AgentStationProfilesResponse applied = await simulator.Agent
            .ApplyStationProfilesAsync(
                lease.LeaseToken,
                new ApplyAgentStationProfilesRequest(
                    "synthetic-station",
                    [
                        new AgentStationProfileDefinition(
                            "synthetic-station",
                            "Renamed synthetic station",
                            "simulator")
                    ]));
        Assert.Equal("Renamed synthetic station", Assert.Single(applied.Profiles).Name);
        AgentStationProfilesResponse updated = await simulator.Agent
            .UpdateStationProfileAsync(
                lease.LeaseToken,
                "synthetic-station",
                new UpdateAgentStationProfileRequest(
                    "Updated synthetic station",
                    "simulator"));
        Assert.Equal("Updated synthetic station", Assert.Single(updated.Profiles).Name);
        Assert.Single((await simulator.Agent.ActivateStationProfileAsync(
            lease.LeaseToken,
            "synthetic-station")).Profiles);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            simulator.Agent.CreateStationProfileAsync(
                lease.LeaseToken,
                new CreateAgentStationProfileRequest(
                    "Second synthetic station",
                    "simulator")));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            simulator.Agent.DeleteStationProfileAsync(
                lease.LeaseToken,
                "synthetic-station"));

        Assert.Equal(
            AgentDeviceConnectionState.Connected,
            (await simulator.Agent.ConnectRadioAsync(lease.LeaseToken))
                .Radio.ConnectionState);
        Assert.Equal(
            AgentDeviceConnectionState.Connected,
            (await simulator.Agent.RefreshRadioAsync(lease.LeaseToken))
                .Radio.ConnectionState);
        QsoRobotArmStatus armed = await simulator.Agent.ArmQsoRobotAsync(
            lease.LeaseToken,
            new QsoRobotArmRequest(
                AgentProtocol.QsoRobotArmConfirmation,
                7_030_000,
                13,
                18,
                30,
                1));
        Assert.True(armed.IsArmed);
        Assert.False((await simulator.Agent.DisarmQsoRobotAsync(
            lease.LeaseToken)).IsArmed);
    }

    [Fact]
    public async Task DefaultTransmitTimingIsRealMorseTimeAndExplicitScaleAccelerates()
    {
        SimulatorEventHub events = new(TimeProvider.System);
        using SimulatorState state = new(TimeProvider.System, events);
        OperatorLeaseResponse lease = state.AcquireLease(
            new AcquireOperatorLeaseRequest("timing-test", 30));
        state.ConfigureReceive(
            lease.LeaseToken,
            new ConfigureReceiveRequest(7_030_000, AgentRadioMode.Cw));
        SendCwRequest request = new(
            "E E",
            48,
            7_030_000,
            13,
            AgentProtocol.ManualCwConfirmation,
            HumanizedTiming: false);
        TimeSpan planned = HumanizedCwKeyingPlanner.Create(
            request.Text,
            request.WordsPerMinute,
            request.HumanizedTiming)
            .TotalDuration;

        Stopwatch realTime = Stopwatch.StartNew();
        await state.SendManualCwAsync(
            lease.LeaseToken,
            request,
            CancellationToken.None);
        realTime.Stop();
        Assert.True(
            realTime.Elapsed >= planned - TimeSpan.FromMilliseconds(30),
            $"Elapsed {realTime.Elapsed}; planned {planned}.");

        state.SetTimeScale(new SimulationTimingRequest(20));
        Stopwatch accelerated = Stopwatch.StartNew();
        await state.SendManualCwAsync(
            lease.LeaseToken,
            request,
            CancellationToken.None);
        accelerated.Stop();
        Assert.True(accelerated.Elapsed < realTime.Elapsed / 3);
    }

    [Fact]
    public async Task StopCancelsTransmissionAndRestoresReceiveWithoutLease()
    {
        SimulatorEventHub events = new(TimeProvider.System);
        using SimulatorState state = new(TimeProvider.System, events);
        OperatorLeaseResponse lease = state.AcquireLease(
            new AcquireOperatorLeaseRequest("stop-test", 30));
        state.ConfigureReceive(
            lease.LeaseToken,
            new ConfigureReceiveRequest(7_030_000, AgentRadioMode.Cw));
        Task<SendCwResponse> send = state.SendManualCwAsync(
            lease.LeaseToken,
            new SendCwRequest(
                "E E E",
                6,
                7_030_000,
                13,
                AgentProtocol.ManualCwConfirmation),
            CancellationToken.None);
        await WaitUntilAsync(
            () => state.GetStatus().Radio.IsTransmitting,
            TimeSpan.FromSeconds(2));

        StopResponse stop = state.Stop();
        SendCwResponse interrupted = await send;
        AgentStatusResponse restored = state.GetStatus();
        Assert.True(stop.Accepted);
        Assert.False(interrupted.Accepted);
        Assert.True(interrupted.RadioStateRestored);
        Assert.False(restored.Radio.IsTransmitting);
        Assert.Equal(AgentActivity.Receiving, restored.Activity);
        Assert.False(state.GetArmStatus().IsArmed);
    }

    [Fact]
    public async Task HttpStopAndDisconnectDuringTxReturnControlledRestoredState()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        OperatorLeaseResponse lease = await simulator.Agent.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("safety-test", 30));
        await simulator.Agent.ConfigureReceiveAsync(
            lease.LeaseToken,
            new ConfigureReceiveRequest(7_030_000, AgentRadioMode.Cw));

        Task<SendCwResponse> stoppedSend = simulator.Agent.SendCwAsync(
            lease.LeaseToken,
            new SendCwRequest(
                "E E E",
                6,
                7_030_000,
                13,
                AgentProtocol.ManualCwConfirmation));
        await WaitUntilAsync(
            async () => (await simulator.Agent.GetStatusAsync()).Radio.IsTransmitting,
            TimeSpan.FromSeconds(2));
        await simulator.Agent.StopAsync();
        SendCwResponse stopped = await stoppedSend;
        Assert.False(stopped.Accepted);
        Assert.True(stopped.RadioStateRestored);
        Assert.False((await simulator.Agent.GetStatusAsync()).Radio.IsTransmitting);

        await simulator.Agent.StartAudioMonitorAsync(lease.LeaseToken);
        Task<SendCwResponse> disconnectedSend = simulator.Agent.SendCwAsync(
            lease.LeaseToken,
            new SendCwRequest(
                "E E E",
                6,
                7_030_000,
                13,
                AgentProtocol.ManualCwConfirmation));
        await WaitUntilAsync(
            async () => (await simulator.Agent.GetStatusAsync()).Radio.IsTransmitting,
            TimeSpan.FromSeconds(2));
        AgentStatusResponse disconnected = await simulator.Agent
            .DisconnectRadioAsync(lease.LeaseToken);
        SendCwResponse interrupted = await disconnectedSend;
        Assert.False(interrupted.Accepted);
        Assert.True(interrupted.RadioStateRestored);
        Assert.Equal(
            AgentDeviceConnectionState.Disconnected,
            disconnected.Radio.ConnectionState);
        Assert.False(disconnected.Radio.IsTransmitting);
        Assert.False(disconnected.Audio.IsMonitoring);
    }

    [Fact]
    public async Task VirtualRxUsesMorseDurationAndDoesNotDecodeEarlyAtDefaultScale()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        await using IAsyncEnumerator<AgentEvent> events = simulator.Agent
            .WatchEventsAsync(timeout.Token)
            .GetAsyncEnumerator(timeout.Token);
        await ReadUntilAsync(
            events,
            events.MoveNextAsync().AsTask(),
            static item => item.Type == AgentEventType.AudioVisualizationUpdated,
            timeout.Token);
        Stopwatch stopwatch = Stopwatch.StartNew();
        Task<AgentEvent> receive = simulator.Control.InjectAsync(
            new SimulationInjectRequest("TEST", 18, 720),
            timeout.Token);

        await WaitUntilAsync(
            async () => (await simulator.Control.GetStateAsync()).VirtualRxActive,
            TimeSpan.FromSeconds(2));
        SimulationControlState active = await simulator.Control.GetStateAsync();
        double duration = Assert.IsType<double>(active.VirtualRxDurationSeconds);
        Assert.True(duration > 1);
        Assert.InRange(active.VirtualRxProgress, 0, 0.99);

        AgentEvent signalFrame = await ReadUntilAsync(
            events,
            events.MoveNextAsync().AsTask(),
            static item => item.AudioVisualization?.SpectrumDbfs.Max() > -35,
            timeout.Token);
        Assert.True(signalFrame.AudioVisualization?.RmsDbfs > -40);
        await Task.Delay(100, timeout.Token);
        Assert.False(receive.IsCompleted);
        SimulationControlState progressing = await simulator.Control.GetStateAsync();
        Assert.True(progressing.VirtualRxActive);
        Assert.InRange(progressing.VirtualRxProgress, 0, 0.99);

        AgentEvent decoded = await receive;
        stopwatch.Stop();

        Assert.Equal(AgentEventType.CwDecoded, decoded.Type);
        Assert.Equal("TEST", decoded.DecodedCw?.Text);
        Assert.True(
            stopwatch.Elapsed >= TimeSpan.FromSeconds(duration * 0.8),
            $"Virtual RX completed too early: {stopwatch.Elapsed} for {duration:F2} s plan.");
        SimulationControlState finished = await simulator.Control.GetStateAsync();
        Assert.False(finished.VirtualRxActive);
        Assert.Equal(1, finished.VirtualRxProgress);
    }

    [Fact]
    public async Task ExplicitTimeScaleAcceleratesVirtualRx()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        await simulator.Control.SetTimeScaleAsync(50);
        Stopwatch stopwatch = Stopwatch.StartNew();
        Task<AgentEvent> receive = simulator.Control.InjectAsync(
            new SimulationInjectRequest("TEST TEST", 18, 680));

        await WaitUntilAsync(
            async () => (await simulator.Control.GetStateAsync()).VirtualRxActive,
            TimeSpan.FromSeconds(2));
        SimulationControlState active = await simulator.Control.GetStateAsync();
        double scaledDuration = Assert.IsType<double>(active.VirtualRxDurationSeconds);
        AgentEvent decoded = await receive;
        stopwatch.Stop();

        Assert.Equal(AgentEventType.CwDecoded, decoded.Type);
        Assert.InRange(scaledDuration, 0.01, 0.5);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(1),
            $"timeScale did not accelerate virtual RX: {stopwatch.Elapsed}.");
    }

    [Theory]
    [InlineData(ClientScenarioKind.ForeignCq)]
    [InlineData(ClientScenarioKind.PartialDecode)]
    [InlineData(ClientScenarioKind.AiChat)]
    public async Task InitialScenarioMessageUsesVirtualOnAirLifecycle(
        ClientScenarioKind scenario)
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        await simulator.Control.SetTimeScaleAsync(5);
        Task<AgentEvent> start = simulator.Control.StartScenarioAsync(
            new SimulationStartRequest(
                scenario,
                "XX1TEST",
                18,
                AutomaticReplies: false));

        await WaitUntilAsync(
            async () => (await simulator.Control.GetStateAsync()).VirtualRxActive,
            TimeSpan.FromSeconds(2));
        Assert.False(start.IsCompleted);
        Assert.InRange(
            (await simulator.Control.GetStateAsync()).VirtualRxProgress,
            0,
            0.99);

        AgentEvent decoded = await start;
        Assert.Equal(AgentEventType.CwDecoded, decoded.Type);
        Assert.False((await simulator.Control.GetStateAsync()).VirtualRxActive);
    }

    [Fact]
    public async Task PauseStopResetAndDisconnectCancelPendingVirtualRxWithoutDecode()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        const string longSignal = "CQ CQ CQ DE XX1TEST XX1TEST K";

        Task<AgentEvent> pausedReceive = simulator.Control.StartScenarioAsync(
            new SimulationStartRequest(
                ClientScenarioKind.ForeignCq,
                "XX1TEST",
                6,
                AutomaticReplies: false));
        await WaitUntilAsync(
            async () => (await simulator.Control.GetStateAsync()).VirtualRxActive,
            TimeSpan.FromSeconds(2));
        SimulationControlState paused = await simulator.Control.PauseAsync();
        Assert.True(paused.IsPaused);
        Assert.False(paused.VirtualRxActive);
        Assert.Equal(0, paused.ScenarioStep);
        Assert.NotEqual(AgentEventType.CwDecoded, (await pausedReceive).Type);

        await simulator.Control.ResumeAsync();
        Task<AgentEvent> stoppedReceive = simulator.Control.InjectAsync(
            new SimulationInjectRequest(longSignal, 6));
        await WaitUntilAsync(
            async () => (await simulator.Control.GetStateAsync()).VirtualRxActive,
            TimeSpan.FromSeconds(2));
        await simulator.Agent.StopAsync();
        Assert.NotEqual(AgentEventType.CwDecoded, (await stoppedReceive).Type);
        Assert.False((await simulator.Control.GetStateAsync()).VirtualRxActive);

        Task<AgentEvent> resetReceive = simulator.Control.InjectAsync(
            new SimulationInjectRequest(longSignal, 6));
        await WaitUntilAsync(
            async () => (await simulator.Control.GetStateAsync()).VirtualRxActive,
            TimeSpan.FromSeconds(2));
        SimulationControlState reset = await simulator.Control.ResetAsync();
        Assert.NotEqual(AgentEventType.CwDecoded, (await resetReceive).Type);
        Assert.False(reset.VirtualRxActive);
        Assert.Equal(ClientScenarioKind.Manual, reset.Scenario);

        OperatorLeaseResponse lease = await simulator.Agent.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("rx-cancel-test", 30));
        Task<AgentEvent> disconnectedReceive = simulator.Control.InjectAsync(
            new SimulationInjectRequest(longSignal, 6));
        await WaitUntilAsync(
            async () => (await simulator.Control.GetStateAsync()).VirtualRxActive,
            TimeSpan.FromSeconds(2));
        AgentStatusResponse disconnected = await simulator.Agent.DisconnectRadioAsync(
            lease.LeaseToken);
        Assert.NotEqual(AgentEventType.CwDecoded, (await disconnectedReceive).Type);
        Assert.False((await simulator.Control.GetStateAsync()).VirtualRxActive);
        Assert.Equal(
            AgentDeviceConnectionState.Disconnected,
            disconnected.Radio.ConnectionState);
    }

    [Fact]
    public async Task SimulationControlSupportsRxScenarioPauseStepStopAndReset()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        SimulationControlState initial = await simulator.Control.GetStateAsync();
        Assert.False(initial.HardwareAccessPossible);
        Assert.Equal(1, initial.TimeScale);
        await simulator.Control.SetTimeScaleAsync(100);

        AgentEvent injected = await simulator.Control.InjectAsync(
            new SimulationInjectRequest(
                "CQ CQ DE XX1TEST",
                17,
                650));
        Assert.Equal(AgentEventType.CwDecoded, injected.Type);
        Assert.Equal("CQ CQ DE XX1TEST", injected.DecodedCw?.Text);

        AgentEvent started = await simulator.Control.StartScenarioAsync(
            new SimulationStartRequest(
                ClientScenarioKind.CompleteQso,
                "XX1TEST",
                18,
                AutomaticReplies: false));
        Assert.Equal(AgentEventType.StatusChanged, started.Type);

        SimulationControlState paused = await simulator.Control.PauseAsync();
        Assert.True(paused.IsPaused);
        await simulator.Control.StepAsync();
        AgentEvent stepped = await simulator.Control.StepAsync();
        Assert.Contains("599", stepped.DecodedCw?.Text, StringComparison.Ordinal);
        Assert.False((await simulator.Control.ResumeAsync()).IsPaused);

        SimulationControlState stopped = await simulator.Control.StopAsync();
        Assert.Equal(ClientScenarioKind.Manual, stopped.Scenario);
        SimulationControlState reset = await simulator.Control.ResetAsync();
        Assert.Equal(1, reset.TimeScale);
        Assert.Empty((await simulator.Agent.GetLogbookAsync()).Entries);
    }

    [Fact]
    public async Task AutomaticVirtualCorrespondentCompletesSyntheticQso()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        IAsyncEnumerator<AgentEvent> events = simulator.Agent
            .WatchEventsAsync(timeout.Token)
            .GetAsyncEnumerator(timeout.Token);
        try
        {
            await ReadUntilAsync(
                events,
                events.MoveNextAsync().AsTask(),
                static item => item.Type == AgentEventType.AudioVisualizationUpdated,
                timeout.Token);
            await simulator.Control.SetTimeScaleAsync(100, timeout.Token);
            await simulator.Control.StartScenarioAsync(
                new SimulationStartRequest(
                    ClientScenarioKind.CompleteQso,
                    "XX1TEST",
                    18,
                    AutomaticReplies: true),
                timeout.Token);
            OperatorLeaseResponse lease = await simulator.Agent.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest("scenario-test", 30),
                timeout.Token);
            await simulator.Agent.ConfigureReceiveAsync(
                lease.LeaseToken,
                new ConfigureReceiveRequest(7_030_000, AgentRadioMode.Cw),
                timeout.Token);

            string[] transmissions =
            [
                "CQ CQ DE XX0TEST K",
                "XX1TEST DE XX0TEST 599 K",
                "XX1TEST DE XX0TEST R TU K"
            ];
            string[] expectedReplies =
            [
                "XX0TEST DE XX1TEST K",
                "RST 579",
                "73 SK"
            ];
            for (int index = 0; index < transmissions.Length; index++)
            {
                await simulator.Agent.SendCwAsync(
                    lease.LeaseToken,
                    new SendCwRequest(
                        transmissions[index],
                        18,
                        7_030_000,
                        13,
                        AgentProtocol.ManualCwConfirmation),
                    timeout.Token);
                string expected = expectedReplies[index];
                AgentEvent reply = await ReadUntilAsync(
                    events,
                    events.MoveNextAsync().AsTask(),
                    item => item.Type == AgentEventType.CwDecoded &&
                        item.DecodedCw?.Text.Contains(
                            expected,
                            StringComparison.Ordinal) == true,
                    timeout.Token);
                Assert.Contains(
                    expected,
                    reply.DecodedCw?.Text,
                    StringComparison.Ordinal);
            }

            await WaitUntilAsync(
                async () => (await simulator.Agent.GetLogbookAsync(
                    cancellationToken: timeout.Token)).Entries.Count == 1,
                TimeSpan.FromSeconds(2));
            AgentLogbookResponse logbook = await simulator.Agent.GetLogbookAsync(
                cancellationToken: timeout.Token);
            Assert.Equal("XX1TEST", Assert.Single(logbook.Entries).Callsign);
        }
        finally
        {
            try
            {
                await events.DisposeAsync();
            }
            catch (NotSupportedException)
            {
                // Kestrel's test response stream can already be disposed by cancellation.
            }
        }
    }

    [Fact]
    public async Task SsePublishesSyntheticRxTxAndDynamicAudioEvents()
    {
        await using RunningSimulator simulator = await RunningSimulator.StartAsync();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        IAsyncEnumerator<AgentEvent> events = simulator.Agent
            .WatchEventsAsync(timeout.Token)
            .GetAsyncEnumerator(timeout.Token);
        try
        {
            await simulator.Control.SetTimeScaleAsync(100, timeout.Token);
            AgentEvent audio = await ReadUntilAsync(
                events,
                events.MoveNextAsync().AsTask(),
                static item => item.Type == AgentEventType.AudioVisualizationUpdated,
                timeout.Token);
            Assert.NotNull(audio.AudioVisualization);
            Assert.Equal(96, audio.AudioVisualization.SpectrumDbfs.Length);

            await simulator.Control.InjectAsync(
                new SimulationInjectRequest("XX0TEST DE XX1TEST K"));
            AgentEvent decoded = await ReadUntilAsync(
                events,
                events.MoveNextAsync().AsTask(),
                static item => item.Type == AgentEventType.CwDecoded,
                timeout.Token);
            Assert.Equal("XX0TEST DE XX1TEST K", decoded.DecodedCw?.Text);

            OperatorLeaseResponse lease = await simulator.Agent.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest("event-test", 30),
                timeout.Token);
            await simulator.Agent.ConfigureReceiveAsync(
                lease.LeaseToken,
                new ConfigureReceiveRequest(14_050_000, AgentRadioMode.Cw),
                timeout.Token);
            await simulator.Control.SetTimeScaleAsync(100, timeout.Token);
            Task<SendCwResponse> send = simulator.Agent.SendCwAsync(
                lease.LeaseToken,
                new SendCwRequest(
                    "E E",
                    18,
                    14_050_000,
                    13,
                    AgentProtocol.ManualCwConfirmation),
                timeout.Token);
            AgentEvent tx = await ReadUntilAsync(
                events,
                events.MoveNextAsync().AsTask(),
                static item => item.Type == AgentEventType.CwTransmitStarted,
                timeout.Token);
            Assert.Equal(AgentEventCodes.For(AgentEventType.CwTransmitStarted), tx.Code);
            Assert.True((await send).RadioStateRestored);
        }
        finally
        {
            try
            {
                await events.DisposeAsync();
            }
            catch (NotSupportedException)
            {
                // Kestrel's test response stream can already be disposed by cancellation.
            }
        }
    }

    [Fact]
    public async Task LogbookIsInMemoryAndDoesNotSurviveHostRestart()
    {
        await using (RunningSimulator first = await RunningSimulator.StartAsync())
        {
            OperatorLeaseResponse lease = await first.Agent.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest("log-test", 30));
            await first.Agent.AppendQsoLogAsync(
                lease.LeaseToken,
                new AppendQsoLogRequest(
                    DateTimeOffset.UtcNow,
                    "XX1TEST",
                    7_030_000));
            Assert.Single((await first.Agent.GetLogbookAsync()).Entries);
        }

        await using RunningSimulator second = await RunningSimulator.StartAsync();
        Assert.Empty((await second.Agent.GetLogbookAsync()).Entries);
    }

    [Fact]
    public async Task ParentProcessExitTriggersGracefulHostShutdown()
    {
        using Process parent = Process.Start(new ProcessStartInfo(
            "powershell.exe",
            "-NoProfile -NonInteractive -Command Start-Sleep -Milliseconds 700")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException(
            "Could not start the synthetic parent process.");
        await using WebApplication app = SimulatorHostApplication.Create(
            [],
            new SimulatorHostOptions(
                new Uri("http://127.0.0.1:0"),
                AllowLan: false,
                parent.Id));
        await app.StartAsync();

        await parent.WaitForExitAsync();
        await WaitUntilAsync(
            () => app.Lifetime.ApplicationStopping.IsCancellationRequested,
            TimeSpan.FromSeconds(4));
        Assert.True(app.Lifetime.ApplicationStopping.IsCancellationRequested);
    }

    private static async Task<AgentEvent> ReadUntilAsync(
        IAsyncEnumerator<AgentEvent> events,
        Task<bool> pendingMove,
        Func<AgentEvent, bool> predicate,
        CancellationToken cancellationToken)
    {
        Task<bool> move = pendingMove;
        while (await move.WaitAsync(cancellationToken))
        {
            if (predicate(events.Current))
            {
                return events.Current;
            }
            move = events.MoveNextAsync().AsTask();
        }
        throw new EndOfStreamException("Simulator SSE ended before the expected event.");
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.Elapsed >= timeout)
            {
                throw new TimeoutException("Condition was not reached in time.");
            }
            await Task.Delay(10);
        }
    }

    private static async Task WaitUntilAsync(
        Func<Task<bool>> condition,
        TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!await condition())
        {
            if (stopwatch.Elapsed >= timeout)
            {
                throw new TimeoutException("Condition was not reached in time.");
            }
            await Task.Delay(10);
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "CWCopilot.sln")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("CWCopilot repository root was not found.");
    }

    private sealed class RunningSimulator : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _agentHttp;
        private readonly HttpClient _eventHttp;
        private readonly HttpClient _controlHttp;

        private RunningSimulator(
            WebApplication app,
            Uri baseAddress)
        {
            _app = app;
            _agentHttp = new HttpClient();
            _eventHttp = new HttpClient();
            _controlHttp = new HttpClient();
            Agent = new AgentApiClient(
                _agentHttp,
                baseAddress,
                clientInstance: "simulator-integration",
                eventHttpClient: _eventHttp);
            Control = new SimulationHttpControlClient(_controlHttp, baseAddress);
        }

        public IAgentApiClient Agent { get; }

        public SimulationHttpControlClient Control { get; }

        public static async Task<RunningSimulator> StartAsync()
        {
            WebApplication app = SimulatorHostApplication.Create(
                [],
                new SimulatorHostOptions(
                    new Uri("http://127.0.0.1:0"),
                    AllowLan: false));
            await app.StartAsync();
            return new RunningSimulator(app, GetBoundAddress(app));
        }

        public async ValueTask DisposeAsync()
        {
            _agentHttp.Dispose();
            _eventHttp.Dispose();
            _controlHttp.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        private static Uri GetBoundAddress(WebApplication app)
        {
            IServer server = app.Services.GetRequiredService<IServer>();
            IServerAddressesFeature? addresses =
                server.Features.Get<IServerAddressesFeature>();
            return new Uri(Assert.Single(addresses?.Addresses ?? []));
        }
    }
}
