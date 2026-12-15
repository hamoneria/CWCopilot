using CWCopilot.Agent;
using CWCopilot.Agent.Client;
using CWCopilot.Cli;
using CWCopilot.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class StationSessionTests
{
    [Theory]
    [InlineData(AgentRunMode.QsoRobot)]
    [InlineData(AgentRunMode.AiRobot)]
    public async Task ServerShutdownJoinsActiveRobotWithoutWaitingForClosedHttpListener(AgentRunMode mode)
    {
        await using Station station = await Station.StartAsync();
        if (mode == AgentRunMode.AiRobot) await EnableOfflineAiAsync(station);
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic operator", 300));
        StationSessionSnapshot before = await station.Client.GetStationSessionAsync();
        await station.Client.StartStationSessionAsync(lease.LeaseToken, new(before.Revision, mode, new(14_060_000), true));
        await WaitForAsync(station.Client, static value => value.Stage == "listening" && value.RunState == StationSessionRunState.Running);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        await station.App.StopAsync(deadline.Token);
        StationSessionService service = station.App.Services.GetRequiredService<StationSessionService>();
        Assert.False(service.AutomationActive);
        Assert.False(service.IsReady);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(lease.LeaseToken,
            new(before.Revision, mode, new(14_060_000), true), CancellationToken.None));
        Assert.False(station.App.Services.GetRequiredService<AgentRuntimeState>().GetSnapshot(null).Radio.IsTransmitting);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostHeadlessStartResponseNeverRetriesStartAndRequestsSafePause(bool timeout)
    {
        await using Station station = await Station.StartAsync();
        using DropStartResponseHandler handler = new(timeout);
        using HttpClient http = new(handler);
        AgentApiClient disrupted = new(http, station.Origin, Station.Token);
        using StringWriter output = new();
        int result = await AgentCliCommand.RunAsync(["agent", "robot", "qso", "--frequency-hz", "14060000",
            "--confirm", AgentProtocol.QsoRobotArmConfirmation], output, disrupted);
        Assert.Equal(4, result);
        Assert.Equal(1, handler.Starts);
        Assert.Equal(1, handler.Pauses);
        StationSessionSnapshot paused = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Paused);
        Assert.Empty(paused.History);
        Assert.False((await station.Client.GetStatusAsync()).Radio.IsTransmitting);
    }

    [Theory]
    [InlineData("qso", AgentRunMode.QsoRobot)]
    [InlineData("ai", AgentRunMode.AiRobot)]
    public async Task HeadlessUsesSavedServerSettingsRejectsSecondRobotAndPausesWithoutExtraTransmit(string mode, AgentRunMode runMode)
    {
        await using Station station = await Station.StartAsync();
        if (runMode == AgentRunMode.AiRobot) await EnableOfflineAiAsync(station);
        OperatorLeaseResponse lease = await station.Client.AcquireLeaseAsync(new("synthetic settings editor", 300));
        StationSessionSnapshot before = await station.Client.GetStationSessionAsync();
        StationAutomationSettings automation = new(14_060_000, WordsPerMinute: 48, MaximumTotalTransmissions: 2, MaximumAiMessages: 10,
            Correspondents: new(["XX2TEST"], ["XX3TEST"]));
        await station.Client.UpdateStationSessionAsync(lease.LeaseToken,
            new(before.Revision, runMode, Automation: automation));
        await station.Client.ReleaseLeaseAsync(lease.LeaseToken);
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(30));
        using StringWriter output = new();
        Task<int> running = AgentCliCommand.RunAsync(["agent", "session", "start", mode, "--confirm-tx"], output,
            station.Client, stop.Token);
        StationSessionSnapshot active = await WaitForAsync(station.Client, static value => value.Stage == "listening" && value.RunState == StationSessionRunState.Running);
        Assert.NotNull(active.Automation);
        Assert.Equal(automation with { Correspondents = null }, active.Automation with { Correspondents = null });
        Assert.Equal(automation.Correspondents!.PriorityCallsigns, active.Automation.Correspondents!.PriorityCallsigns);
        Assert.Equal(automation.Correspondents.ExcludedCallsigns, active.Automation.Correspondents.ExcludedCallsigns);
        Assert.Equal(runMode, active.Mode);
        Assert.True(station.App.Services.GetRequiredService<StationSessionService>().AutomationActive);
        using StringWriter secondOutput = new();
        int second = await AgentCliCommand.RunAsync(["agent", "session", "start", mode, "--confirm-tx"], secondOutput, station.Client);
        Assert.NotEqual(0, second);
        Assert.Equal(active.StationProfileId, (await station.Client.GetStationSessionAsync()).StationProfileId);
        stop.Cancel();
        Assert.Equal(130, await running.WaitAsync(TimeSpan.FromSeconds(10)));
        StationSessionSnapshot paused = await station.Client.GetStationSessionAsync();
        Assert.Equal(StationSessionRunState.Paused, paused.RunState);
        Assert.Empty(paused.History);
        Assert.False((await station.Client.GetStatusAsync()).Radio.IsTransmitting);
        Assert.True((await station.Client.GetStatusAsync()).Audio.IsMonitoring);
        using StringWriter statusOutput = new();
        Assert.Equal(0, await AgentCliCommand.RunAsync(["agent", "session", "status"], statusOutput, station.Client));
        Assert.Contains("Paused", statusOutput.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("qso", AgentProtocol.QsoRobotArmConfirmation, AgentRunMode.QsoRobot)]
    [InlineData("cq", AgentProtocol.QsoRobotArmConfirmation, AgentRunMode.QsoRobot)]
    [InlineData("ai", AiRobotAgentCommand.Confirmation, AgentRunMode.AiRobot)]
    public async Task ExistingHeadlessCommandsAlsoRunOnServer(string mode, string confirmation, AgentRunMode runMode)
    {
        await using Station station = await Station.StartAsync();
        if (runMode == AgentRunMode.AiRobot) await EnableOfflineAiAsync(station);
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(30));
        using StringWriter output = new();
        Task<int> running = AgentCliCommand.RunAsync(["agent", "robot", mode, "--frequency-hz", "14060000", "--confirm", confirmation],
            output, station.Client, stop.Token);
        StationSessionSnapshot active = await WaitForAsync(station.Client, static value => value.RunState == StationSessionRunState.Running);
        Assert.Equal(runMode, active.Mode);
        Assert.True(station.App.Services.GetRequiredService<StationSessionService>().AutomationActive);
        Assert.Equal(mode == "cq", active.Automation!.InitiateCq);
        stop.Cancel();
        Assert.Equal(130, await running.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Empty((await station.Client.GetStationSessionAsync()).History);
    }

    private sealed class DropStartResponseHandler : DelegatingHandler
    {
        private readonly bool _timeout;
        public DropStartResponseHandler(bool timeout) : base(new SocketsHttpHandler { UseProxy = false }) => _timeout = timeout;
        public int Starts { get; private set; }
        public int Pauses { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/session/pause", StringComparison.Ordinal)) Pauses++;
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
            if (request.RequestUri.AbsolutePath.EndsWith("/session/start", StringComparison.Ordinal))
            {
                Starts++;
                response.Dispose();
                if (_timeout) throw new TaskCanceledException("synthetic lost start response timeout");
                throw new HttpRequestException("synthetic lost start response");
            }
            return response;
        }
    }
}
