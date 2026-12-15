using System.Diagnostics;
using System.Net;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;

namespace CWCopilot.IntegrationTests;

public sealed class VirtualAgentTxSafetyVerificationTests
{
    private const long FrequencyHz = 7_030_000;
    private const int Power = 13;
    private const int Wpm = 20;
    private const string LongSyntheticMessage =
        "CQ CQ DE XX0TEST XX0TEST TEST TEST K";

    [Fact]
    public async Task ManualTransmitHasRealMidTxStateAndCompletesInReceive()
    {
        await using VirtualAgentTestHost host = await VirtualAgentTestHost.StartAsync();
        using HttpClient http = host.CreateHttpClient("tx-timing-verifier");
        AgentApiClient client = new(http, host.BaseAddress);
        OperatorLeaseResponse lease = await client.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("Synthetic timing controller", 60));

        Stopwatch stopwatch = Stopwatch.StartNew();
        Task<SendCwResponse> send = client.SendCwAsync(
            lease.LeaseToken,
            ManualRequest(LongSyntheticMessage));
        AgentStatusResponse midTx = await WaitForStatusAsync(
            client,
            static status => status.Radio.IsTransmitting,
            TimeSpan.FromSeconds(3));

        Assert.Equal(AgentActivity.Transmitting, midTx.Activity);
        Assert.False(send.IsCompleted);
        await Task.Delay(250);
        Assert.False(
            send.IsCompleted,
            "Virtual TX completed immediately instead of following Morse timing.");

        SendCwResponse response = await send.WaitAsync(TimeSpan.FromSeconds(30));
        stopwatch.Stop();
        AgentStatusResponse restored = await client.GetStatusAsync();

        Assert.True(response.Accepted);
        Assert.True(response.RadioStateRestored);
        Assert.True(
            stopwatch.Elapsed >= TimeSpan.FromSeconds(1),
            $"Virtual TX was unrealistically short: {stopwatch.Elapsed}.");
        Assert.False(restored.Radio.IsTransmitting);
        Assert.NotEqual(AgentActivity.Transmitting, restored.Activity);
    }

    [Fact]
    public async Task EmergencyStopWithoutLeaseInterruptsTxAndRestoresReceivePromptly()
    {
        await using VirtualAgentTestHost host = await VirtualAgentTestHost.StartAsync();
        using HttpClient controllerHttp = host.CreateHttpClient("stop-controller");
        using HttpClient viewerHttp = host.CreateHttpClient("stop-viewer");
        AgentApiClient controller = new(controllerHttp, host.BaseAddress);
        AgentApiClient viewer = new(viewerHttp, host.BaseAddress);
        OperatorLeaseResponse lease = await controller.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("Synthetic stop controller", 60));
        Task<SendCwResponse> send = controller.SendCwAsync(
            lease.LeaseToken,
            ManualRequest(LongSyntheticMessage));
        await WaitForStatusAsync(
            viewer,
            static status => status.Radio.IsTransmitting,
            TimeSpan.FromSeconds(3));

        Stopwatch stopLatency = Stopwatch.StartNew();
        StopResponse stop = await viewer.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
        await ObserveInterruptedSendAsync(send);
        AgentStatusResponse restored = await WaitForStatusAsync(
            viewer,
            static status => !status.Radio.IsTransmitting,
            TimeSpan.FromSeconds(2));
        stopLatency.Stop();

        Assert.True(stop.Accepted);
        Assert.False(restored.Radio.IsTransmitting);
        Assert.True(
            stopLatency.Elapsed < TimeSpan.FromSeconds(2),
            $"STOP latency exceeded the verification bound: {stopLatency.Elapsed}.");
    }

    [Fact]
    public async Task DisconnectDuringTxCancelsTransmissionAudioAndRadioState()
    {
        await using VirtualAgentTestHost host = await VirtualAgentTestHost.StartAsync();
        using HttpClient http = host.CreateHttpClient("disconnect-controller");
        AgentApiClient client = new(http, host.BaseAddress);
        OperatorLeaseResponse lease = await client.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("Synthetic disconnect controller", 60));
        await client.StartAudioMonitorAsync(lease.LeaseToken);
        Task<SendCwResponse> send = client.SendCwAsync(
            lease.LeaseToken,
            ManualRequest(LongSyntheticMessage));
        await WaitForStatusAsync(
            client,
            static status => status.Radio.IsTransmitting,
            TimeSpan.FromSeconds(3));

        AgentStatusResponse disconnected = await client
            .DisconnectRadioAsync(lease.LeaseToken)
            .WaitAsync(TimeSpan.FromSeconds(2));
        await ObserveInterruptedSendAsync(send);

        Assert.Equal(
            AgentDeviceConnectionState.Disconnected,
            disconnected.Radio.ConnectionState);
        Assert.False(disconnected.Radio.IsTransmitting);
        Assert.False(disconnected.Audio.IsMonitoring);
    }

    [Fact]
    public async Task AbortedSendRequestCannotLeaveVirtualAgentInTransmit()
    {
        await using VirtualAgentTestHost host = await VirtualAgentTestHost.StartAsync();
        using HttpClient http = host.CreateHttpClient("aborted-request-controller");
        AgentApiClient client = new(http, host.BaseAddress);
        OperatorLeaseResponse lease = await client.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("Synthetic aborted request controller", 60));
        using CancellationTokenSource request = new();
        Task<SendCwResponse> send = client.SendCwAsync(
            lease.LeaseToken,
            ManualRequest(LongSyntheticMessage),
            request.Token);
        await WaitForStatusAsync(
            client,
            static status => status.Radio.IsTransmitting,
            TimeSpan.FromSeconds(3));

        request.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await send);
        AgentStatusResponse restored = await WaitForStatusAsync(
            client,
            static status => !status.Radio.IsTransmitting,
            TimeSpan.FromSeconds(2));

        Assert.False(restored.Radio.IsTransmitting);
    }

    [Fact]
    public async Task RobotTransmitRequiresArmAndRobotConfirmation()
    {
        await using VirtualAgentTestHost host = await VirtualAgentTestHost.StartAsync();
        using HttpClient http = host.CreateHttpClient("robot-safety-controller");
        AgentApiClient client = new(http, host.BaseAddress);
        OperatorLeaseResponse lease = await client.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("Synthetic robot controller", 60));
        SendCwRequest manualConfirmation = ManualRequest("E");

        HttpRequestException notArmed = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.SendQsoRobotCwAsync(lease.LeaseToken, manualConfirmation));
        Assert.True(
            notArmed.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict);

        QsoRobotArmStatus arm = await client.ArmQsoRobotAsync(
            lease.LeaseToken,
            new QsoRobotArmRequest(
                AgentProtocol.QsoRobotArmConfirmation,
                FrequencyHz,
                Power,
                Wpm,
                DurationSeconds: 60,
                MaximumMessages: 1));
        Assert.True(arm.IsArmed);

        SendCwResponse sent = await client.SendQsoRobotCwAsync(
            lease.LeaseToken,
            manualConfirmation with
            {
                Confirmation = AgentProtocol.QsoRobotCwConfirmation
            });
        Assert.True(sent.Accepted);
        Assert.True(sent.RadioStateRestored);
        Assert.False((await client.GetQsoRobotArmStatusAsync()).IsArmed);
    }

    private static SendCwRequest ManualRequest(string text) =>
        new(
            text,
            Wpm,
            FrequencyHz,
            Power,
            AgentProtocol.ManualCwConfirmation);

    private static async Task<AgentStatusResponse> WaitForStatusAsync(
        AgentApiClient client,
        Func<AgentStatusResponse, bool> predicate,
        TimeSpan timeout)
    {
        using CancellationTokenSource deadline = new(timeout);
        while (true)
        {
            AgentStatusResponse status = await client.GetStatusAsync(deadline.Token);
            if (predicate(status))
            {
                return status;
            }

            await Task.Delay(20, deadline.Token);
        }
    }

    private static async Task ObserveInterruptedSendAsync(Task<SendCwResponse> send)
    {
        try
        {
            SendCwResponse response = await send.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(response.Accepted);
            Assert.True(response.RadioStateRestored);
        }
        catch (HttpRequestException exception)
        {
            Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        }
    }
}
