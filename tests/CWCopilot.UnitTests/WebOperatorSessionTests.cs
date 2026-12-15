using System.Runtime.CompilerServices;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Web;
using Microsoft.Extensions.Logging.Abstractions;

namespace CWCopilot.UnitTests;

public sealed class WebOperatorSessionTests
{
    [Fact]
    public async Task TwoWebClientsOfOneAgentAreControlPanelsOfTheSameStation()
    {
        FakeAgentClient agent = new() { EnforceSingleLease = true };
        using WebOperatorSession first = new(
            agent,
            NullLogger<WebOperatorSession>.Instance);
        using WebOperatorSession second = new(
            agent,
            NullLogger<WebOperatorSession>.Instance);

        WebControlStatus firstControl = await first.AcquireAsync(CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.AcquireAsync(CancellationToken.None));

        Assert.True(firstControl.HasControl);
        Assert.False(second.GetStatus().HasControl);
        Assert.NotEqual(firstControl.ClientName, second.GetStatus().ClientName);

        await first.ReleaseAsync(CancellationToken.None);
        WebControlStatus secondControl = await second.AcquireAsync(CancellationToken.None);

        Assert.True(secondControl.HasControl);
    }

    [Fact]
    public async Task WebClientsOfDifferentAgentsControlIndependentStations()
    {
        FakeAgentClient stationA = new() { EnforceSingleLease = true };
        FakeAgentClient stationC = new() { EnforceSingleLease = true };
        using WebOperatorSession first = new(
            stationA,
            NullLogger<WebOperatorSession>.Instance);
        using WebOperatorSession second = new(
            stationC,
            NullLogger<WebOperatorSession>.Instance);

        WebControlStatus firstControl = await first.AcquireAsync(CancellationToken.None);
        WebControlStatus secondControl = await second.AcquireAsync(CancellationToken.None);

        Assert.True(firstControl.HasControl);
        Assert.True(secondControl.HasControl);
        Assert.Equal(1, stationA.AcquireCalls);
        Assert.Equal(1, stationC.AcquireCalls);
    }

    [Fact]
    public async Task ConfirmedManualTransmitUsesLeaseAndResumesReceive()
    {
        FakeAgentClient agent = new();
        using WebOperatorSession session = new(
            agent,
            NullLogger<WebOperatorSession>.Instance);
        await session.AcquireAsync(CancellationToken.None);

        SendCwResponse response = await session.TransmitAsync(
            new WebTransmitRequest("XX0TEST", 20, 144_050_000, 13, Confirmed: true),
            CancellationToken.None);

        Assert.True(response.Accepted);
        Assert.Equal(1, agent.SendCalls);
        Assert.Equal(1, agent.StartAudioCalls);
        Assert.Equal(0, agent.StopCalls);
        Assert.Equal(AgentProtocol.ManualCwConfirmation, agent.LastSend?.Confirmation);
        Assert.Equal("XX0TEST", agent.LastSend?.Text);
    }

    [Fact]
    public async Task ManualTransmitFailureRequestsIndependentStop()
    {
        FakeAgentClient agent = new() { FailSend = true };
        using WebOperatorSession session = new(
            agent,
            NullLogger<WebOperatorSession>.Instance);
        await session.AcquireAsync(CancellationToken.None);

        await Assert.ThrowsAsync<HttpRequestException>(() => session.TransmitAsync(
            new WebTransmitRequest("XX0TEST", 20, 144_050_000, 13, Confirmed: true),
            CancellationToken.None));

        Assert.Equal(1, agent.StopCalls);
    }

    [Fact]
    public async Task ManualTransmitRequiresExplicitBrowserConfirmation()
    {
        FakeAgentClient agent = new();
        using WebOperatorSession session = new(
            agent,
            NullLogger<WebOperatorSession>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.TransmitAsync(
            new WebTransmitRequest("XX0TEST", 20, 144_050_000, 13),
            CancellationToken.None));

        Assert.Equal(0, agent.SendCalls);
    }

    internal sealed class FakeAgentClient : IAgentApiClient
    {
        private readonly AgentStatusResponse _status = new(
            AgentProtocol.Version,
            1,
            DateTimeOffset.UtcNow,
            AgentRunMode.Manual,
            AgentActivity.Receiving,
            new AgentRadioStatus(
                "Synthetic radio",
                AgentDeviceConnectionState.Connected,
                144_050_000,
                "Cw",
                false,
                true,
                null),
            new AgentAudioStatus(
                AgentDeviceConnectionState.Connected,
                "Synthetic audio",
                true,
                null),
            null);

        public bool FailSend { get; init; }
        public bool EnforceSingleLease { get; init; }
        public int AcquireCalls { get; private set; }
        public int SendCalls { get; private set; }
        public int StartAudioCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int AppendQsoCalls { get; private set; }
        public int WatchCalls { get; private set; }
        public bool FailFirstEventWatch { get; init; }
        public AgentEvent? EventToWatch { get; set; }
        public IReadOnlyList<AgentEvent>? EventsToWatch { get; set; }
        public SendCwRequest? LastSend { get; private set; }
        public AppendQsoLogRequest? LastQso { get; private set; }

        public Task<AgentStatusResponse> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_status);

        public Task<AgentSettingsResponse> GetSettingsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentSettingsResponse(
                new AgentOperatorProfile("XX0TEST", null, null, null, null, null),
                new AgentHardwareSettings(
                    "Synthetic radio",
                    "COM999",
                    19_200,
                    "Synthetic audio",
                    true,
                    ["2 m"])));

        public Task<OperatorLeaseResponse> AcquireLeaseAsync(
            AcquireOperatorLeaseRequest request,
            CancellationToken cancellationToken = default)
        {
            AcquireCalls++;
            if (EnforceSingleLease && ActiveLease)
            {
                throw new InvalidOperationException(
                    "Synthetic station is already controlled by another client.");
            }

            ActiveLease = true;
            return Task.FromResult(new OperatorLeaseResponse(
                "synthetic-lease-token",
                request.ClientName,
                DateTimeOffset.UtcNow.AddMinutes(2)));
        }

        private bool ActiveLease { get; set; }

        public Task<AgentStatusResponse> ConnectRadioAsync(
            string leaseToken,
            CancellationToken cancellationToken = default) => Task.FromResult(_status);

        public Task<SendCwResponse> SendCwAsync(
            string leaseToken,
            SendCwRequest request,
            CancellationToken cancellationToken = default)
        {
            SendCalls++;
            LastSend = request;
            return FailSend
                ? Task.FromException<SendCwResponse>(new HttpRequestException("Synthetic failure."))
                : Task.FromResult(new SendCwResponse(
                    true,
                    request.Text.Length,
                    request.WordsPerMinute,
                    true,
                    DateTimeOffset.UtcNow));
        }

        public Task<AgentStatusResponse> StartAudioMonitorAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            StartAudioCalls++;
            return Task.FromResult(_status);
        }

        public Task<StopResponse> StopAsync(CancellationToken cancellationToken = default)
        {
            StopCalls++;
            return Task.FromResult(new StopResponse(true, 2, DateTimeOffset.UtcNow));
        }

        public Task ReleaseLeaseAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            ActiveLease = false;
            return Task.CompletedTask;
        }

        public Task<AgentHealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentLogbookResponse> GetLogbookAsync(int limit = 100, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentLogbookEntry> AppendQsoLogAsync(
            string leaseToken,
            AppendQsoLogRequest request,
            CancellationToken cancellationToken = default)
        {
            AppendQsoCalls++;
            LastQso = request;
            return Task.FromResult(new AgentLogbookEntry(
                request.StartedAtUtc,
                request.Callsign,
                request.FrequencyHz / 1_000_000m,
                "CW",
                request.RstSent,
                request.RstReceived));
        }
        public Task<AgentDiagnosticsResponse> GetDiagnosticsAsync(int limit = 20, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentOperatorProfile> UpdateOperatorProfileAsync(string leaseToken, UpdateOperatorProfileRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentHardwareSettings> UpdateTransmitBandsAsync(string leaseToken, UpdateTransmitBandsRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<QsoRobotArmStatus> GetQsoRobotArmStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new QsoRobotArmStatus(
                true,
                false,
                null,
                null,
                null,
                null,
                0));
        public Task<QsoRobotArmStatus> ArmQsoRobotAsync(string leaseToken, QsoRobotArmRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<QsoRobotArmStatus> DisarmQsoRobotAsync(string leaseToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<OperatorLeaseResponse> RenewLeaseAsync(string leaseToken, RenewOperatorLeaseRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentStatusResponse> RefreshRadioAsync(string leaseToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentStatusResponse> ConfigureReceiveAsync(string leaseToken, ConfigureReceiveRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<SendCwResponse> SendQsoRobotCwAsync(string leaseToken, SendCwRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentStatusResponse> DisconnectRadioAsync(string leaseToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(_status);
        public Task<AgentStatusResponse> StopAudioMonitorAsync(string leaseToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<AgentEvent> WatchEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            WatchCalls++;
            if (FailFirstEventWatch && WatchCalls == 1)
            {
                throw new TaskCanceledException("Synthetic relay interruption");
            }

            if (EventToWatch is not null)
            {
                AgentEvent agentEvent = EventToWatch;
                EventToWatch = null;
                yield return agentEvent;
            }
            if (EventsToWatch is not null)
            {
                IReadOnlyList<AgentEvent> agentEvents = EventsToWatch;
                EventsToWatch = null;
                foreach (AgentEvent agentEvent in agentEvents)
                {
                    yield return agentEvent;
                }
            }

            await Task.CompletedTask;
        }
    }
}
