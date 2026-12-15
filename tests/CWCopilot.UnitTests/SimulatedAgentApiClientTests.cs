using CWCopilot.Agent.Client;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class SimulatedAgentApiClientTests
{
    [Fact]
    public async Task RepeatedHealthReadsPreserveServerStartAndActiveOperatorLease()
    {
        HealthClock clock = new();
        await using SimulatedAgentApiClient client = new(clock);
        AgentHealthResponse first = await client.GetHealthAsync();
        OperatorLeaseResponse lease = await client.AcquireLeaseAsync(new("synthetic operator", 300));
        clock.Now += TimeSpan.FromSeconds(10);
        AgentHealthResponse second = await client.GetHealthAsync();
        Assert.Equal(first.StartedAtUtc, second.StartedAtUtc);
        Assert.Equal(clock.Now, second.TimestampUtc);
        Assert.NotEqual(first.TimestampUtc, second.TimestampUtc);
        Assert.Equal(lease.ClientName, (await client.GetStatusAsync()).OperatorLease!.ClientName);
    }

    private sealed class HealthClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task UsesSyntheticIdentityAndNeverReportsHardwareRadio()
    {
        await using SimulatedAgentApiClient client = new();

        AgentSettingsResponse settings = await client.GetSettingsAsync();
        AgentStatusResponse status = await client.GetStatusAsync();

        Assert.Equal("XX0TEST", settings.Operator!.Callsign);
        Assert.Equal("virtual-cw", settings.RadioModelId);
        Assert.Equal("Virtual CW radio", status.Radio.Model);
        Assert.False(status.Radio.IsTransmitting);
    }

    [Fact]
    public async Task ManualInjectionFlowsThroughNormalAgentEventStream()
    {
        await using SimulatedAgentApiClient client = new();
        await using IAsyncEnumerator<AgentEvent> events =
            client.WatchEventsAsync().GetAsyncEnumerator();
        Task<bool> waiting = events.MoveNextAsync().AsTask();

        await client.InjectDecodedCwAsync("XX0TEST DE XX1TEST K");

        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(AgentEventType.CwDecoded, events.Current.Type);
        Assert.Equal("XX0TEST DE XX1TEST K", events.Current.DecodedCw!.Text);
        Assert.Equal("SIM_CW_DECODED", events.Current.Code);
    }

    [Fact]
    public async Task VirtualTransmitAlwaysReturnsToReceive()
    {
        await using SimulatedAgentApiClient client = new();
        string leaseToken = await AcquireAsync(client);
        SendCwResponse response = await client.SendCwAsync(
            leaseToken,
            new SendCwRequest(
                "CQ CQ DE XX0TEST K",
                20,
                14_050_000,
                13,
                AgentProtocol.ManualCwConfirmation));

        AgentStatusResponse status = await client.GetStatusAsync();
        Assert.True(response.Accepted);
        Assert.True(response.RadioStateRestored);
        Assert.False(status.Radio.IsTransmitting);
    }

    [Fact]
    public async Task CompleteQsoScenarioAdvancesThroughAnswerExchangeAndClosing()
    {
        await using SimulatedAgentApiClient client = new();
        string leaseToken = await AcquireAsync(client);
        await client.StartScenarioAsync(SimulationScenarioKind.CompleteQso, speed: 10);
        await using IAsyncEnumerator<AgentEvent> events =
            client.WatchEventsAsync().GetAsyncEnumerator();

        Task<AgentEvent> answerWaiting = NextDecodedAsync(events);
        await SendAsync(client, leaseToken, "CQ CQ DE XX0TEST K");
        AgentEvent answer = await answerWaiting;
        Task<AgentEvent> exchangeWaiting = NextDecodedAsync(events);
        await SendAsync(client, leaseToken, "XX1TEST DE XX0TEST KN");
        AgentEvent exchange = await exchangeWaiting;
        Task<AgentEvent> closingWaiting = NextDecodedAsync(events);
        await SendAsync(
            client,
            leaseToken,
            "XX1TEST DE XX0TEST R RST 579 NAME TEST QTH TEST BK");
        AgentEvent closing = await closingWaiting;

        Assert.Equal("XX0TEST DE XX1TEST K", answer.DecodedCw!.Text);
        Assert.Contains("RST 579", exchange.DecodedCw!.Text, StringComparison.Ordinal);
        Assert.Contains("73 SK", closing.DecodedCw!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SyntheticLogbookAppendPublishesStructuredQsoEvent()
    {
        await using SimulatedAgentApiClient client = new();
        string leaseToken = await AcquireAsync(client);
        await using IAsyncEnumerator<AgentEvent> events =
            client.WatchEventsAsync().GetAsyncEnumerator();
        DateTimeOffset started = DateTimeOffset.UtcNow;

        Task<AgentEvent> loggedWaiting = NextAsync(events, AgentEventType.QsoLogged);
        await client.AppendQsoLogAsync(
            leaseToken,
            new AppendQsoLogRequest(started, "XX1TEST", 14_050_000, "579", "579"));

        AgentEvent logged = await loggedWaiting;
        Assert.Equal("XX1TEST", logged.LoggedQso!.Callsign);
    }

    [Fact]
    public async Task StepInjectsExactlyOneEventWhileScenarioIsPaused()
    {
        await using SimulatedAgentApiClient client = new();
        await client.StartScenarioAsync(SimulationScenarioKind.NoReply);
        client.PauseScenario();
        await using IAsyncEnumerator<AgentEvent> events =
            client.WatchEventsAsync().GetAsyncEnumerator();

        Task<AgentEvent> decodedWaiting = NextDecodedAsync(events);
        await client.StepScenarioAsync();
        AgentEvent decoded = await decodedWaiting;

        Assert.Equal("...", decoded.DecodedCw!.Text);
        Assert.True(client.IsPaused);
    }

    [Fact]
    public async Task LeaseAndRobotArmAreStatefulAndEnforced()
    {
        await using SimulatedAgentApiClient client = new();
        string leaseToken = await AcquireAsync(client);

        QsoRobotArmStatus initial = await client.GetQsoRobotArmStatusAsync();
        Assert.False(initial.IsArmed);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            client.SendQsoRobotCwAsync(
                leaseToken,
                RobotRequest("CQ CQ DE XX0TEST K")));

        QsoRobotArmStatus armed = await client.ArmQsoRobotAsync(
            leaseToken,
            new QsoRobotArmRequest(
                AgentProtocol.QsoRobotArmConfirmation,
                14_050_000,
                13,
                20,
                60,
                2));
        Assert.True(armed.IsArmed);
        Assert.Equal(2, armed.RemainingMessages);

        await client.SendQsoRobotCwAsync(
            leaseToken,
            RobotRequest("CQ CQ DE XX0TEST K"));
        QsoRobotArmStatus afterSend = await client.GetQsoRobotArmStatusAsync();
        Assert.True(afterSend.IsArmed);
        Assert.Equal(1, afterSend.RemainingMessages);

        QsoRobotArmStatus disarmed =
            await client.DisarmQsoRobotAsync(leaseToken);
        Assert.False(disarmed.IsArmed);
        Assert.False((await client.GetQsoRobotArmStatusAsync()).IsArmed);
    }

    [Fact]
    public async Task StopCancelsInFlightVirtualTransmitAndLeavesReceiveSafe()
    {
        await using SimulatedAgentApiClient client = new();
        string leaseToken = await AcquireAsync(client);
        await client.StartScenarioAsync(SimulationScenarioKind.CompleteQso, speed: 0.1);

        Task<SendCwResponse> transmit = client.SendCwAsync(
            leaseToken,
            new SendCwRequest(
                "CQ CQ DE XX0TEST K",
                20,
                14_050_000,
                13,
                AgentProtocol.ManualCwConfirmation));
        await Task.Delay(50);

        await client.StopAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transmit);
        AgentStatusResponse status = await client.GetStatusAsync();
        Assert.False(status.Radio.IsTransmitting);
        Assert.Equal(AgentActivity.Idle, status.Activity);
        Assert.False((await client.GetQsoRobotArmStatusAsync()).IsArmed);
    }

    [Fact]
    public async Task RejectsWrongLeaseAndMissingManualConfirmation()
    {
        await using SimulatedAgentApiClient client = new();
        string leaseToken = await AcquireAsync(client);
        SendCwRequest request = new(
            "CQ CQ DE XX0TEST K",
            20,
            14_050_000,
            13,
            "NOT_CONFIRMED");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            client.SendCwAsync("wrong-token", request));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.SendCwAsync(leaseToken, request));
    }

    [Theory]
    [InlineData(
        SimulationScenarioKind.ForeignCq,
        AgentEventType.CwDecoded,
        "CQ CQ DE XX1TEST XX1TEST K")]
    [InlineData(
        SimulationScenarioKind.PartialDecode,
        AgentEventType.CwDecoded,
        "CQ ?Q DE XX1T?ST K")]
    [InlineData(
        SimulationScenarioKind.AiChat,
        AgentEventType.CwDecoded,
        "XX0TEST DE XX1TEST WX SUNNY HERE HW CPY BK")]
    [InlineData(
        SimulationScenarioKind.AgentError,
        AgentEventType.Error,
        null)]
    public async Task AutomaticScenarioPublishesExpectedFirstEvent(
        SimulationScenarioKind scenario,
        AgentEventType expectedType,
        string? expectedText)
    {
        await using SimulatedAgentApiClient client = new();
        await using IAsyncEnumerator<AgentEvent> events =
            client.WatchEventsAsync().GetAsyncEnumerator();
        Task<AgentEvent> waiting = NextAsync(events, expectedType);

        await client.StartScenarioAsync(scenario, speed: 10);

        AgentEvent published = await waiting;
        Assert.Equal(expectedText, published.DecodedCw?.Text);
        Assert.Equal(scenario, client.Scenario);
    }

    [Fact]
    public async Task MultipleCallersScenarioPublishesBothCallersInOrder()
    {
        await using SimulatedAgentApiClient client = new();
        await using IAsyncEnumerator<AgentEvent> events =
            client.WatchEventsAsync().GetAsyncEnumerator();
        Task<AgentEvent> firstWaiting = NextDecodedAsync(events);
        await client.StartScenarioAsync(SimulationScenarioKind.MultipleCallers, speed: 10);
        AgentEvent first = await firstWaiting;
        AgentEvent second = await NextDecodedAsync(events);

        Assert.Equal("XX0TEST DE XX1TEST K", first.DecodedCw!.Text);
        Assert.Equal("XX0TEST DE XX2TEST K", second.DecodedCw!.Text);
    }

    [Fact]
    public async Task PauseResumeAndResetControlScenarioState()
    {
        await using SimulatedAgentApiClient client = new();
        await client.StartScenarioAsync(SimulationScenarioKind.NoReply);
        client.PauseScenario();
        await using IAsyncEnumerator<AgentEvent> events =
            client.WatchEventsAsync().GetAsyncEnumerator();
        Task<bool> waiting = events.MoveNextAsync().AsTask();

        await client.InjectDecodedCwAsync("XX0TEST DE XX1TEST K");
        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);

        client.ResumeScenario();
        await client.InjectDecodedCwAsync("XX0TEST DE XX1TEST K");
        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(
            "XX0TEST DE XX1TEST K",
            events.Current.DecodedCw!.Text);

        await client.ResetScenarioAsync();

        Assert.Equal(SimulationScenarioKind.Manual, client.Scenario);
        Assert.False(client.IsPaused);
        Assert.False((await client.GetStatusAsync()).Radio.IsTransmitting);
    }

    private static Task<SendCwResponse> SendAsync(
        SimulatedAgentApiClient client,
        string leaseToken,
        string text) =>
        client.SendCwAsync(
            leaseToken,
            new SendCwRequest(
                text,
                20,
                14_050_000,
                13,
                AgentProtocol.ManualCwConfirmation));

    private static async Task<string> AcquireAsync(SimulatedAgentApiClient client)
    {
        OperatorLeaseResponse lease = await client.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("Synthetic test client", 120));
        return lease.LeaseToken;
    }

    private static SendCwRequest RobotRequest(string text) => new(
        text,
        20,
        14_050_000,
        13,
        AgentProtocol.QsoRobotCwConfirmation);

    private static async Task<AgentEvent> NextDecodedAsync(
        IAsyncEnumerator<AgentEvent> events) =>
        await NextAsync(events, AgentEventType.CwDecoded);

    private static async Task<AgentEvent> NextAsync(
        IAsyncEnumerator<AgentEvent> events,
        AgentEventType expectedType)
    {
        // The full suite renders WPF windows and runs decoder tests in parallel.
        // Keep this bounded, but leave enough scheduling headroom for the
        // synthetic event producer on a saturated CI/Windows host.
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        while (await events.MoveNextAsync().AsTask().WaitAsync(timeout.Token))
        {
            if (events.Current.Type == expectedType)
            {
                return events.Current;
            }
        }
        throw new InvalidOperationException(
            $"Synthetic {expectedType} event was not emitted.");
    }
}
