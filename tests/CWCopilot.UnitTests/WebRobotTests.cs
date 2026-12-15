using CWCopilot.Domain.Qso;
using CWCopilot.Runtime.Qso;
using CWCopilot.Web;

namespace CWCopilot.UnitTests;

public sealed class WebRobotTests
{
    [Fact]
    public void PolicyKeepsWaitOnlyAndPeriodicCqDistinct()
    {
        WebRobotPreview waitOnly = WebRobotPolicy.Create(
            new WebRobotRequest(144_050_000, InitiateCq: false));
        WebRobotPreview periodicCq = WebRobotPolicy.Create(
            new WebRobotRequest(144_050_000, InitiateCq: true));

        Assert.False(waitOnly.InitiateCq);
        Assert.DoesNotContain("up to 3 CQ", waitOnly.Plan, StringComparison.Ordinal);
        Assert.True(periodicCq.InitiateCq);
        Assert.Contains("up to 3 CQ", periodicCq.Plan, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(144_550_000, 20, 13, 3_600)]
    [InlineData(144_050_000, 49, 13, 3_600)]
    [InlineData(144_050_000, 20, 256, 3_600)]
    [InlineData(144_050_000, 20, 13, 29)]
    public void PolicyRejectsUnsafeRobotOptions(
        long frequencyHz,
        int wordsPerMinute,
        int power,
        int sessionSeconds)
    {
        Assert.Throws<InvalidOperationException>(() => WebRobotPolicy.Create(
            new WebRobotRequest(
                frequencyHz,
                wordsPerMinute,
                power,
                sessionSeconds)));
    }

    [Fact]
    public void PolicyAcceptsFullCwSpeedAndPowerAboveFormerRobotCap()
    {
        WebRobotPreview preview = WebRobotPolicy.Create(
            new WebRobotRequest(144_050_000, 48, 200, 3_600));

        Assert.Equal(48, preview.WordsPerMinute);
        Assert.Equal(200, preview.RfPowerLevel);
    }

    [Fact]
    public async Task StartRequiresExplicitArmConfirmation()
    {
        WebOperatorSessionTests.FakeAgentClient agent = new();
        FakeRobotExecutor executor = new();
        using WebRobotSession session = new(agent, executor, TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartRobotAsync(
            new WebRobotRequest(144_050_000),
            CancellationToken.None));

        Assert.Equal(0, executor.RunCalls);
        Assert.False(session.GetStatus().Active);
    }

    [Fact]
    public async Task RobotReportsLiveTransmissionAndIndependentStop()
    {
        WebOperatorSessionTests.FakeAgentClient agent = new();
        FakeRobotExecutor executor = new();
        using WebRobotSession session = new(agent, executor, TimeProvider.System);

        WebRobotStatus started = await session.StartRobotAsync(
            new WebRobotRequest(
                144_050_000,
                SessionDurationSeconds: 60,
                Confirmation: "QSO_ROBOT_TX_ARM"),
            CancellationToken.None);
        await WaitUntilAsync(() => session.GetStatus().CurrentTransmission is not null);

        Assert.True(started.Active);
        Assert.Equal(1, executor.RunCalls);
        Assert.Equal("CQ DE XX0TEST", session.GetStatus().CurrentTransmission?.Text);

        WebRobotStatus stopped = await session.StopRobotAsync(CancellationToken.None);

        Assert.False(stopped.Active);
        Assert.Equal("stopped", stopped.Outcome);
        Assert.Equal(1, agent.StopCalls);
    }

    [Fact]
    public async Task CompletedRunnerPublishesTerminalRobotState()
    {
        WebOperatorSessionTests.FakeAgentClient agent = new();
        FakeRobotExecutor executor = new() { CompleteImmediately = true };
        using WebRobotSession session = new(agent, executor, TimeProvider.System);

        await session.StartRobotAsync(
            new WebRobotRequest(
                144_050_000,
                SessionDurationSeconds: 60,
                Confirmation: "QSO_ROBOT_TX_ARM"),
            CancellationToken.None);
        await WaitUntilAsync(() => !session.GetStatus().Active);

        Assert.Equal("qso_completed", session.GetStatus().Outcome);
        Assert.Equal("COMPLETED", session.GetStatus().Activity);
        Assert.Null(session.GetStatus().Error);
        Assert.Equal(0, agent.StopCalls);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class FakeRobotExecutor : IWebRobotExecutor
    {
        public bool CompleteImmediately { get; init; }

        public int RunCalls { get; private set; }

        public async Task<QsoRobotAgentRunResult> RunAsync(
            QsoRobotAgentRunOptions options,
            IQsoRobotAgentAuditSink auditSink,
            IQsoRobotAgentProgressSink progressSink,
            CancellationToken cancellationToken)
        {
            RunCalls++;
            await progressSink.ReportAsync(
                new QsoRobotAgentProgress(
                    "transmitting_cq",
                    0,
                    3,
                    TransmitText: "CQ DE XX0TEST"),
                cancellationToken);
            if (CompleteImmediately)
            {
                return new QsoRobotAgentRunResult(
                    true,
                    "qso_completed",
                    QsoPhase.Completed,
                    []);
            }
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new QsoRobotAgentRunResult(
                false,
                "unreachable",
                QsoPhase.Listening,
                []);
        }
    }
}
