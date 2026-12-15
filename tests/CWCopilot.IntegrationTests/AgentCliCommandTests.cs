using System.Diagnostics;
using CWCopilot.Agent.Client;
using CWCopilot.AI;
using CWCopilot.Cli;
using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.Runtime.Ai;
using CWCopilot.Runtime.Qso;
using CWCopilot.Storage.Settings;

namespace CWCopilot.IntegrationTests;

public sealed class AgentCliCommandTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuccessfulRobotKeepsServerReceiveWithoutRestart(bool ai)
    {
        FakeAgentClient client = new() { PublishRobotScenario = true, KeepAudioMonitoringAfterRobotTransmission = true };
        if (ai)
        {
            AiRobotAgentRunner runner = new(client, new RecordingAiProvider("TNX FER CALL"), new(),
                new FixedTimeProvider(DateTimeOffset.UnixEpoch));
            Assert.True((await runner.RunAsync(new(14_060_000, MaximumMessages: 1))).Completed);
        }
        else
        {
            QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(DateTimeOffset.UnixEpoch));
            Assert.True((await runner.RunAsync(new(14_060_000, ContinueAfterCompletedQso: false))).Completed);
        }
        Assert.False(client.StopWasCalled);
        Assert.True(client.RadioConnected);
        Assert.True(client.AudioMonitoring);
        Assert.True(client.LeaseWasReleased);
        Assert.Equal(1, client.AudioStartCalls);
    }

    [Theory]
    [InlineData(false, "stop")]
    [InlineData(true, "stop")]
    [InlineData(false, "restore")]
    [InlineData(true, "restore")]
    [InlineData(false, "cancel")]
    [InlineData(true, "cancel")]
    [InlineData(false, "lease")]
    [InlineData(true, "lease")]
    [InlineData(false, "external_cancel")]
    [InlineData(true, "external_cancel")]
    public async Task RobotNeverResumesAfterUnsafeTransmissionOrLossOfControl(bool ai, string interruption)
    {
        using CancellationTokenSource cancellation = new();
        FakeAgentClient client = new()
        {
            PublishRobotScenario = true,
            DisconnectAfterRobotTransmission = interruption == "stop",
            FailRobotRestore = interruption == "restore",
            CancelRobotTransmission = interruption == "cancel",
            RevokeLeaseAfterRobotTransmission = interruption == "lease",
            RobotTransmissionCompleted = interruption == "external_cancel" ? cancellation.Cancel : null
        };
        async Task RunAsync()
        {
            if (ai)
            {
                AiRobotAgentRunner runner = new(client, new RecordingAiProvider("TNX FER CALL"), new(),
                    new FixedTimeProvider(DateTimeOffset.UnixEpoch));
                Assert.False((await runner.RunAsync(new(14_060_000, MaximumMessages: 1), cancellation.Token)).Completed);
            }
            else
            {
                QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(DateTimeOffset.UnixEpoch));
                Assert.False((await runner.RunAsync(new(14_060_000), cancellation.Token)).Completed);
            }
        }
        if (interruption == "lease") await Assert.ThrowsAsync<HttpRequestException>(RunAsync);
        else if (interruption == "external_cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(RunAsync);
        else await RunAsync();
        Assert.True(client.StopWasCalled);
        Assert.False(client.AudioMonitoring);
        Assert.Equal(1, client.AudioStartCalls);
        Assert.Equal(1, client.RobotSendCalls);
        Assert.False(client.QsoWasLogged);
    }

    [Fact]
    public async Task QsoRunnerDiscardsForeignCompletedTurnBeforeCorrectedReply()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "XX2TEST DE XX1TEST XX1TEST K"),
                CreateDecodedEvent(2, epoch.AddSeconds(2), "XX0TEST DE XX1TEST XX1TEST K"),
                CreateDecodedEvent(3, epoch.AddSeconds(3), "XX0TEST DE XX1TEST RST 579 BK")
            ]
        };
        CWCopilot.Application.Qso.StandardQsoAssistant assistant = new(new CWCopilot.Domain.Operators.OperatorProfile(
            "XX0TEST", "TESTOP", "TESTVILLE", "AA00AA", "TESTLAND", "SAMPLE CITY"), requireTurnEnd: true);
        assistant.ConfirmSent(assistant.PrepareOutgoingCq());
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch), continuingSession: assistant);
        var result = await runner.RunAsync(new(14_060_000));
        Assert.True(result.Completed);
        Assert.Equal([2L, 3L], client.RobotSendEventSequences);
        Assert.All(client.RobotSendTexts, text => Assert.StartsWith("XX1TEST DE XX0TEST", text, StringComparison.Ordinal));
        Assert.Equal("XX1TEST", runner.Session!.RemoteCallsign);
    }

    [Fact]
    public async Task AiRunnerDiscardsForeignCompletedTurnBeforeCorrectedReply()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "XX2TEST DE XX1TEST XX1TEST K"),
                CreateDecodedEvent(2, epoch.AddSeconds(2), "XX0TEST DE XX1TEST XX1TEST K")
            ]
        };
        RecordingAiProvider provider = new("TNX FER CALL");
        AiRobotAgentRunner runner = new(client, provider, new(), new FixedTimeProvider(epoch));
        var result = await runner.RunAsync(new(14_060_000, MaximumMessages: 1));
        Assert.True(result.Completed);
        Assert.Equal([2L], client.RobotSendEventSequences);
        Assert.StartsWith("XX1TEST DE XX0TEST", Assert.Single(client.RobotSendTexts), StringComparison.Ordinal);
        Assert.Single(provider.Requests);
        Assert.Equal("XX0TEST DE XX1TEST XX1TEST K", provider.Requests[0].ReceivedText);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("synthetic-existing-lease")]
    public async Task LegacyAiRunnerStillRejectsMoreThanThreeMessagesBeforeAnyTransmit(string? existingLease)
    {
        FakeAgentClient client = new();
        AiRobotAgentRunner runner = new(client, new OfflineDeterministicAiProvider(), new(), TimeProvider.System);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => runner.RunAsync(new(14_060_000,
            MaximumMessages: 4, ExistingLeaseToken: existingLease)));
        Assert.Equal(0, client.RobotSendCalls);
    }

    [Fact]
    public async Task PendingExchangeChecksWorkedBeforeAgainWithoutSending()
    {
        CWCopilot.Application.Qso.StandardQsoAssistant assistant = new(new CWCopilot.Domain.Operators.OperatorProfile(
            "XX0TEST", "TESTOP", "TESTVILLE", "AA00AA", "TESTLAND", "SAMPLE CITY"), requireTurnEnd: true);
        Assert.NotNull(assistant.ProcessReceived("CQ DE XX1TEST K"));
        FakeAgentClient client = new()
        {
            WorkedBeforeDecision = new(CWCopilot.Contracts.WorkedBeforeDecision.WorkedThisBandWithinWindow,
                "XX1TEST", "20 m", false, DateTimeOffset.UnixEpoch)
        };
        var result = await new QsoRobotAgentRunner(client, new FixedTimeProvider(DateTimeOffset.UnixEpoch),
            continuingSession: assistant).RunAsync(new(14_060_000));
        Assert.Equal("worked_before_skipped", result.Outcome);
        Assert.Empty(client.RobotSendTexts);
        Assert.False(client.QsoWasLogged);
    }

    [Fact]
    public async Task OperatingRequestsConsumeRetriesAndDoNotAdvanceQso()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(2, epoch.AddSeconds(2), "XX0TEST DE XX2TEST AGN K"),
                CreateDecodedEvent(3, epoch.AddSeconds(3), "XX0TEST DE XX1TEST PSE QRS K"),
                CreateDecodedEvent(4, epoch.AddSeconds(4), "XX0TEST DE XX1TEST NAME? K"),
                CreateDecodedEvent(5, epoch.AddSeconds(5), "XX0TEST DE XX1TEST AGN K"),
                CreateDecodedEvent(6, epoch.AddSeconds(6), "XX0TEST DE XX1TEST RST 579 K"),
                CreateDecodedEvent(7, epoch.AddSeconds(7), "XX0TEST DE XX1TEST QRQ K"),
                CreateDecodedEvent(8, epoch.AddSeconds(8), "TU 73 SK")
            ]
        };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch));
        var result = await runner.RunAsync(new(14_060_000));
        Assert.True(result.Completed);
        Assert.Equal([1L, 3L, 4L, 6L, 7L, 8L], client.RobotSendEventSequences);
        Assert.Equal([20, 18, 18, 18, 20, 20], client.RobotSpeeds);
        Assert.Equal(client.RobotSendTexts[0], client.RobotSendTexts[1]);
        Assert.Contains("NAME TESTOP", client.RobotSendTexts[2], StringComparison.Ordinal);
        Assert.Equal("579", runner.Session!.ReceivedRst);
        Assert.True(client.QsoWasLogged);
    }

    [Fact]
    public async Task ModeHandoffPreservesPendingExchangeAndResumesWithoutAnotherCq()
    {
        CWCopilot.Application.Qso.StandardQsoAssistant assistant = new(new CWCopilot.Domain.Operators.OperatorProfile(
            "XX0TEST", "TESTOP", "TESTVILLE", "AA00AA", "TESTLAND", "SAMPLE CITY"), requireTurnEnd: true);
        assistant.ConfirmSent(assistant.PrepareOutgoingCq());
        Assert.NotNull(assistant.ProcessReceived("XX0TEST DE XX1TEST K"));
        using RobotSessionControl control = new();
        control.RequestHandoff();
        FakeAgentClient client = new() { PublishRobotScenario = true };
        QsoRobotAgentRunner first = new(client, new FixedTimeProvider(DateTimeOffset.UnixEpoch),
            sessionControl: control, continuingSession: assistant);
        var interrupted = await first.RunAsync(new(14_060_000, ExistingLeaseToken: "synthetic-secret-token"));
        Assert.Equal("mode_handoff", interrupted.Outcome);
        Assert.Equal(0, client.RobotSendCalls);
        Assert.False(client.StopWasCalled);
        Assert.True(client.RobotWasDisarmed);
        Assert.Equal(QsoPhase.AwaitingExchangeConfirmation, first.Session!.Phase);
        QsoRobotAgentRunner resumed = new(client, new FixedTimeProvider(DateTimeOffset.UnixEpoch), continuingSession: first.Session);
        var result = await resumed.RunAsync(new(14_060_000));
        Assert.True(result.Completed);
        Assert.Equal(2, client.RobotSendCalls);
        Assert.Contains("RST 599", client.RobotSendTexts[0], StringComparison.Ordinal);
        Assert.True(client.QsoWasLogged);
    }
    [Fact]
    public async Task StatusPrintsTypedAgentSnapshot()
    {
        FakeAgentClient client = new();
        StringWriter output = new();

        int exitCode = await AgentCliCommand.RunAsync(["agent", "status"], output, client);

        Assert.Equal(0, exitCode);
        Assert.Contains("revision 3", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Synthetic Radio", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-secret-token", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StopDoesNotRequireOperatorLeaseInClientCommand()
    {
        FakeAgentClient client = new();
        StringWriter output = new();

        int exitCode = await AgentCliCommand.RunAsync(["agent", "stop"], output, client);

        Assert.Equal(0, exitCode);
        Assert.True(client.StopWasCalled);
        Assert.Contains("STOP accepted", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RadioConnectUsesTemporaryLeaseWithoutPrintingItsToken()
    {
        FakeAgentClient client = new();
        StringWriter output = new();

        int exitCode = await AgentCliCommand.RunAsync(
            ["agent", "radio", "connect"],
            output,
            client);

        Assert.Equal(0, exitCode);
        Assert.True(client.RadioConnectWasCalled);
        Assert.True(client.LeaseWasReleased);
        Assert.Contains("Connected", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-secret-token", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AudioStartUsesTemporaryLeaseAndPrintsReceivingState()
    {
        FakeAgentClient client = new();
        StringWriter output = new();

        int exitCode = await AgentCliCommand.RunAsync(
            ["agent", "audio", "start"],
            output,
            client);

        Assert.Equal(0, exitCode);
        Assert.True(client.LeaseWasReleased);
        Assert.Contains("activity: Receiving", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("monitoring True", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-secret-token", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RadioConfigureParsesReceiveSettingsAndRequiresReadBack()
    {
        FakeAgentClient client = new();
        StringWriter output = new();

        int exitCode = await AgentCliCommand.RunAsync(
            [
                "agent", "radio", "configure",
                "--frequency-hz", "144550000",
                "--mode", "Fm",
                "--squelch", "0"
            ],
            output,
            client);

        Assert.Equal(0, exitCode);
        Assert.Equal(144_550_000, client.LastReceiveConfiguration?.FrequencyHz);
        Assert.Equal(AgentRadioMode.Fm, client.LastReceiveConfiguration?.Mode);
        Assert.Equal(0, client.LastReceiveConfiguration?.SquelchLevel);
        Assert.Contains("frequency 144550000 Hz", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HeadlessRobotCompletesSyntheticAgentScenarioAndKeepsPassiveReceive()
    {
        FakeAgentClient client = new() { PublishRobotScenario = true };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(DateTimeOffset.UnixEpoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(14_060_000));

        Assert.True(result.Completed);
        Assert.Equal("completed", result.Outcome);
        Assert.Equal(3, result.Audit.Count);
        Assert.Equal(3, client.RobotSendCalls);
        Assert.True(client.RobotWasArmed);
        Assert.True(client.QsoWasLogged);
        Assert.False(client.StopWasCalled);
        Assert.True(client.RadioConnected);
        Assert.True(client.AudioMonitoring);
        Assert.True(client.LeaseWasReleased);
        Assert.DoesNotContain(
            "XX1TEST",
            string.Join(' ', result.Audit.Select(static item => item.ToString())),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-8)]
    [InlineData(8)]
    public async Task QsoRobotAcceptsAgentDecodeWhenDesktopClockIsSkewed(
        int desktopClockOffsetHours)
    {
        DateTimeOffset agentEpoch =
            new(2026, 7, 27, 12, 0, 0, TimeSpan.Zero);
        FakeAgentClient client = new()
        {
            AgentStatusTimestampUtc = agentEpoch,
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, agentEpoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(
                    2,
                    agentEpoch.AddSeconds(3),
                    "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(
                    3,
                    agentEpoch.AddSeconds(5),
                    "XX0TEST DE XX1TEST TU 73 SK")
            ],
            RobotCompletionTimes =
            [
                agentEpoch.AddSeconds(1.5),
                agentEpoch.AddSeconds(3.5),
                agentEpoch.AddSeconds(5.5)
            ]
        };
        QsoRobotAgentRunner runner = new(
            client,
            new FixedTimeProvider(agentEpoch.AddHours(desktopClockOffsetHours)));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(14_060_000));

        Assert.True(result.Completed);
        Assert.Equal("completed", result.Outcome);
        Assert.Equal(3, client.RobotSendCalls);
        Assert.True(client.QsoWasLogged);
    }

    [Fact]
    public async Task HeadlessRobotSkipsAuthoritativelyWorkedCallWithoutTxOrLog()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST/P K")
            ],
            WorkedBeforeDecision = new WorkedBeforeResponse(
                CWCopilot.Contracts.WorkedBeforeDecision.WorkedThisBandWithinWindow,
                "XX1TEST",
                "20 m",
                AutomaticReplyAllowed: false,
                LastWorkedAtUtc: epoch.AddHours(-1))
        };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(14_060_000));

        Assert.False(result.Completed);
        Assert.Empty(client.RobotSendTexts);
        Assert.False(client.QsoWasLogged);
    }

    [Fact]
    public async Task QsoRobotRetriesExchangeThenEntersObservableCooldown()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        RobotSessionControl control = new();
        CooldownStoppingProgressSink progress = new(control);
        FakeAgentClient client = new()
        {
            HoldEventStreamOpen = true,
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(2, epoch.AddSeconds(2), "NOISE 123 ?"),
                CreateDecodedEvent(
                    3,
                    epoch.AddSeconds(3),
                    "XX0TEST DE XX2TEST UR RST 579 BK")
            ]
        };
        QsoRobotAgentRunner runner = new(
            client,
            new FixedTimeProvider(epoch),
            progressSink: progress,
            sessionControl: control);

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                ExchangeTimeoutSeconds: 5,
                MaximumPhaseRetries: 1,
                CooldownSeconds: 1));

        Assert.True(result.Completed);
        Assert.Equal("soft_stop_completed", result.Outcome);
        Assert.Equal(2, client.RobotSendCalls);
        Assert.Contains("phase_retry_transmitting", progress.Stages);
        Assert.Contains("phase_retry_waiting", progress.Stages);
        Assert.Contains("cooldown", progress.Stages);
        Assert.False(client.QsoWasLogged);
    }

    [Fact]
    public async Task QsoRobotRetriesClosingWithoutAdvancingOnForeignDecode()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        RobotSessionControl control = new();
        CooldownStoppingProgressSink progress = new(control);
        FakeAgentClient client = new()
        {
            HoldEventStreamOpen = true,
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(
                    2,
                    epoch.AddSeconds(2),
                    "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(
                    3,
                    epoch.AddSeconds(3),
                    "XX0TEST DE XX2TEST TU 73 SK")
            ]
        };
        QsoRobotAgentRunner runner = new(
            client,
            new FixedTimeProvider(epoch),
            progressSink: progress,
            sessionControl: control);

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                ClosingTimeoutSeconds: 5,
                MaximumPhaseRetries: 1,
                CooldownSeconds: 1));

        Assert.True(result.Completed);
        Assert.Equal("soft_stop_completed", result.Outcome);
        Assert.Equal(3, client.RobotSendCalls);
        Assert.Contains("phase_retry_transmitting", progress.Stages);
        Assert.Contains("cooldown", progress.Stages);
        Assert.False(client.QsoWasLogged);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SoftStopRequestedDuringQsoFinishesAndLogsCurrentContact(bool continueAfterCompletedQso)
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        RobotSessionControl control = new();
        StageStoppingProgressSink progress = new(control, "awaiting_exchange");
        FakeAgentClient client = new() { PublishRobotScenario = true };
        QsoRobotAgentRunner runner = new(
            client,
            new FixedTimeProvider(epoch),
            progressSink: progress,
            sessionControl: control);

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                ContinueAfterCompletedQso: continueAfterCompletedQso,
                CooldownSeconds: 1));

        Assert.True(result.Completed);
        Assert.Equal("soft_stop_completed", result.Outcome);
        Assert.Equal(3, client.RobotSendCalls);
        Assert.True(client.QsoWasLogged);
        Assert.Contains("soft_stop_requested", progress.Stages);
        Assert.False(client.StopWasCalled);
        Assert.True(client.AudioMonitoring);
        Assert.True(client.RadioConnected);
    }

    [Fact]
    public async Task ReplyOnlyRobotReportsListeningImmediatelyAfterReceiveStartup()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        RobotSessionControl control = new();
        StageStoppingProgressSink progress = new(control, "listening");
        FakeAgentClient client = new()
        {
            HoldEventStreamOpen = true
        };
        QsoRobotAgentRunner runner = new(
            client,
            new FixedTimeProvider(epoch),
            progressSink: progress,
            sessionControl: control);

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                InitiateCq: false));

        Assert.True(result.Completed);
        Assert.Equal("soft_stop_completed", result.Outcome);
        Assert.Equal("listening", progress.Stages[0]);
        Assert.Contains("soft_stop_requested", progress.Stages);
        Assert.False(client.StopWasCalled);
        Assert.True(client.AudioMonitoring);
    }

    [Fact]
    public async Task ImmediateAgentStopDuringCqReplyTimerPreventsAnotherTransmit()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            HoldRobotEventsUntilFirstSend = true,
            RobotScenarioEvents =
            [
                new AgentEvent(
                    1,
                    epoch.AddSeconds(1),
                    AgentEventType.StopRequested,
                    "Synthetic immediate STOP",
                    1)
            ]
        };
        QsoRobotAgentRunner runner = new(
            client,
            new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                InitiateCq: true,
                ListenBeforeTransmitSeconds: 1,
                ReplyWaitSeconds: 5,
                MaximumCqCalls: 3,
                SessionDurationSeconds: 30));

        Assert.False(result.Completed);
        Assert.Equal("stop_requested", result.Outcome);
        Assert.Equal(1, client.RobotSendCalls);
        Assert.False(client.QsoWasLogged);
    }

    [Theory]
    [InlineData("awaiting_exchange", 1, 0)]
    [InlineData("awaiting_closing", 2, 0)]
    [InlineData("phase_retry_waiting", 2, 0)]
    [InlineData("cooldown", 3, 1)]
    public async Task ImmediateStopCancelsEveryRobotPhaseWithoutFurtherTxOrDuplicateAdif(
        string phase,
        int expectedTransmissions,
        int expectedLogEntries)
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        RecordingQsoProgressSink progress = new();
        FakeAgentClient client = new()
        {
            WaitForSecondRobotSendThenStop = phase == "phase_retry_waiting",
            RobotScenarioEvents = phase switch
            {
                "awaiting_exchange" =>
                [
                    CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                    CreateStopEvent(2, epoch.AddSeconds(2))
                ],
                "awaiting_closing" =>
                [
                    CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                    CreateDecodedEvent(
                        2,
                        epoch.AddSeconds(2),
                        "XX0TEST DE XX1TEST UR RST 579 BK"),
                    CreateStopEvent(3, epoch.AddSeconds(3))
                ],
                "phase_retry_waiting" =>
                [
                    CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K")
                ],
                "cooldown" =>
                [
                    CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                    CreateDecodedEvent(
                        2,
                        epoch.AddSeconds(2),
                        "XX0TEST DE XX1TEST UR RST 579 BK"),
                    CreateDecodedEvent(
                        3,
                        epoch.AddSeconds(3),
                        "XX0TEST DE XX1TEST TU 73 SK"),
                    CreateStopEvent(4, epoch.AddSeconds(4))
                ],
                _ => throw new ArgumentOutOfRangeException(nameof(phase))
            }
        };
        QsoRobotAgentRunner runner = new(
            client,
            new FixedTimeProvider(epoch),
            progressSink: progress);

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                ContinueAfterCompletedQso: phase == "cooldown",
                ExchangeTimeoutSeconds: 5,
                MaximumPhaseRetries: 1,
                CooldownSeconds: 5));

        int transmissionsAtStop = client.RobotSendCalls;
        await Task.Delay(250);

        Assert.False(result.Completed);
        Assert.Equal("stop_requested", result.Outcome);
        Assert.Equal(expectedTransmissions, transmissionsAtStop);
        Assert.Equal(transmissionsAtStop, client.RobotSendCalls);
        Assert.Equal(expectedLogEntries, client.AppendQsoLogCalls);
        Assert.True(client.StopWasCalled);
        Assert.False(client.RadioConnected);
        Assert.Contains(phase, progress.Stages);
    }

    [Fact]
    public async Task CooldownIgnoresDecodeUntilDeadlineThenAnswersFreshCq()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioDelayBeforeEvent = new Dictionary<long, TimeSpan>
            {
                [5] = TimeSpan.FromMilliseconds(1_200)
            },
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(
                    2,
                    epoch.AddSeconds(2),
                    "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(
                    3,
                    epoch.AddSeconds(3),
                    "XX0TEST DE XX1TEST TU 73 SK"),
                CreateDecodedEvent(4, epoch.AddSeconds(4), "CQ DE XX2TEST K"),
                CreateDecodedEvent(5, epoch.AddSeconds(5), "CQ DE XX3TEST K"),
                CreateStopEvent(6, epoch.AddSeconds(6))
            ]
        };
        QsoRobotAgentRunner runner = new(
            client,
            new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                ContinueAfterCompletedQso: true,
                CooldownSeconds: 1));

        Assert.Equal("stop_requested", result.Outcome);
        Assert.Equal(4, client.RobotSendCalls);
        Assert.Equal(1, client.AppendQsoLogCalls);
        Assert.DoesNotContain(
            client.RobotSendTexts,
            text => text.Contains("XX2TEST", StringComparison.Ordinal));
        Assert.Contains(
            client.RobotSendTexts,
            text => text.Contains("XX3TEST", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("exchange")]
    [InlineData("closing")]
    public async Task RobotContinuesSuccessfullyAfterPhaseRetry(string phase)
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        RecordingQsoProgressSink progress = new();
        FakeAgentClient client = new()
        {
            RobotSendsRequiredBeforeEvent = phase == "exchange"
                ? new Dictionary<long, int> { [2] = 2, [3] = 3 }
                : new Dictionary<long, int> { [3] = 3 },
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(
                    2,
                    epoch.AddSeconds(2),
                    "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(
                    3,
                    epoch.AddSeconds(3),
                    "XX0TEST DE XX1TEST TU 73 SK")
            ]
        };
        QsoRobotAgentRunner runner = new(
            client,
            new FixedTimeProvider(epoch),
            progressSink: progress);

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                ExchangeTimeoutSeconds: 5,
                ClosingTimeoutSeconds: 5,
                MaximumPhaseRetries: 1));

        Assert.True(result.Completed);
        Assert.Equal("completed", result.Outcome);
        Assert.Equal(4, client.RobotSendCalls);
        Assert.Equal(1, client.AppendQsoLogCalls);
        Assert.Contains("phase_retry_transmitting", progress.Stages);
    }

    [Fact]
    public async Task RestartDoesNotResumeUnfinishedQsoWithoutFreshCq()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient interrupted = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateStopEvent(2, epoch.AddSeconds(2))
            ]
        };
        QsoRobotAgentRunResult interruptedResult =
            await new QsoRobotAgentRunner(
                    interrupted,
                    new FixedTimeProvider(epoch))
                .RunAsync(new QsoRobotAgentRunOptions(14_060_000));

        FakeAgentClient restarted = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(
                    1,
                    epoch.AddSeconds(10),
                    "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(
                    2,
                    epoch.AddSeconds(11),
                    "XX0TEST DE XX1TEST TU 73 SK"),
                CreateDecodedEvent(3, epoch.AddSeconds(12), "CQ DE XX2TEST K"),
                CreateStopEvent(4, epoch.AddSeconds(13))
            ]
        };
        QsoRobotAgentRunResult restartedResult =
            await new QsoRobotAgentRunner(
                    restarted,
                    new FixedTimeProvider(epoch))
                .RunAsync(new QsoRobotAgentRunOptions(14_060_000));

        Assert.Equal("stop_requested", interruptedResult.Outcome);
        Assert.Equal(1, interrupted.RobotSendCalls);
        Assert.Equal(0, interrupted.AppendQsoLogCalls);
        Assert.Equal("stop_requested", restartedResult.Outcome);
        Assert.Equal(1, restarted.RobotSendCalls);
        Assert.Equal([3L], restarted.RobotSendEventSequences);
        Assert.Equal(0, restarted.AppendQsoLogCalls);
    }

    [Fact]
    public async Task HeadlessCqRobotCallsFirstThenCompletesDirectedSyntheticQso()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            HoldRobotEventsUntilFirstSend = true,
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "XX0TEST DE XX1TEST K"),
                CreateDecodedEvent(
                    2,
                    epoch.AddSeconds(2),
                    "XX0TEST DE XX1TEST UR RST 579 579 BK")
            ]
        };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                InitiateCq: true,
                ListenBeforeTransmitSeconds: 0,
                ReplyWaitSeconds: 5));

        Assert.True(result.Completed);
        Assert.Equal(
            [QsoSuggestionKind.CallCq, QsoSuggestionKind.SendExchange, QsoSuggestionKind.CloseQso],
            result.Audit.Select(static item => item.SuggestionKind));
        Assert.Equal(AgentProtocol.MaximumCqRobotMessagesPerArm, client.LastArmRequest?.MaximumMessages);
        Assert.False(client.StopWasCalled);
        Assert.True(client.AudioMonitoring);
        Assert.True(client.RadioConnected);
        Assert.True(client.QsoWasLogged);
    }

    [Fact]
    public async Task CqPatrolAnswersReceivedCqBeforeItsOwnQuietDeadline()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(2, epoch.AddSeconds(2), "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(3, epoch.AddSeconds(3), "XX0TEST DE XX1TEST TU 73 SK")
            ]
        };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                InitiateCq: true,
                ListenBeforeTransmitSeconds: 30,
                ListenBetweenCqCyclesSeconds: 5));

        Assert.True(result.Completed);
        Assert.Equal("completed", result.Outcome);
        Assert.Equal(QsoSuggestionKind.AnswerCq, result.Audit[0].SuggestionKind);
        Assert.DoesNotContain(result.Audit, item => item.SuggestionKind == QsoSuggestionKind.CallCq);
    }

    [Fact]
    public async Task PersistentAnswerOnlyRobotReturnsToWaitingAfterCompletedQso()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioInterEventDelay = TimeSpan.FromMilliseconds(1_200),
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(2, epoch.AddSeconds(2), "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(3, epoch.AddSeconds(3), "XX0TEST DE XX1TEST TU 73 SK"),
                CreateDecodedEvent(4, epoch.AddSeconds(4), "CQ DE XX2TEST K"),
                new AgentEvent(
                    5,
                    epoch.AddSeconds(5),
                    AgentEventType.StopRequested,
                    "Synthetic STOP",
                    5)
            ]
        };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                InitiateCq: false,
                ContinueAfterCompletedQso: true,
                CooldownSeconds: 1));

        Assert.Equal("stop_requested", result.Outcome);
        Assert.True(client.QsoWasLogged);
        Assert.Equal(4, client.RobotSendCalls);
        Assert.Equal(QsoSuggestionKind.AnswerCq, result.Audit[3].SuggestionKind);
        Assert.DoesNotContain(result.Audit, item => item.SuggestionKind == QsoSuggestionKind.CallCq);
    }

    [Fact]
    public async Task DesktopRobotUsesExistingControlLeaseWithoutReleasingIt()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                new AgentEvent(
                    1,
                    epoch.AddSeconds(1),
                    AgentEventType.StopRequested,
                    "Synthetic STOP",
                    1)
            ]
        };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                ExistingLeaseToken: "synthetic-secret-token"));

        Assert.Equal("stop_requested", result.Outcome);
        Assert.False(client.LeaseWasAcquired);
        Assert.False(client.LeaseWasReleased);
        Assert.True(client.RobotWasDisarmed);
    }

    [Fact]
    public async Task HeadlessCqRobotRecordsStoppedTransmissionAndRestoredRadio()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            CancelRobotTransmission = true,
            HoldRobotEventsUntilFirstSend = true,
            RobotScenarioEvents =
            [
                new AgentEvent(
                    1,
                    epoch.AddSeconds(1),
                    AgentEventType.StatusChanged,
                    "Synthetic heartbeat",
                    1)
            ]
        };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                InitiateCq: true,
                MaximumCqCalls: 1,
                ListenBeforeTransmitSeconds: 0,
                ReplyWaitSeconds: 5));

        Assert.False(result.Completed);
        Assert.Equal("transmission_cancelled", result.Outcome);
        QsoRobotAgentAuditEvent audit = Assert.Single(result.Audit);
        Assert.False(audit.AgentAccepted);
        Assert.True(audit.RadioStateRestored);
        Assert.True(client.StopWasCalled);
        Assert.True(client.LeaseWasReleased);
    }

    [Fact]
    public async Task CqReplyDeadlineIsNotPostponedByAgentHeartbeatEvents()
    {
        FakeAgentClient client = new()
        {
            HoldRobotEventsUntilFirstSend = true,
            RobotScenarioEventDelay = TimeSpan.FromSeconds(2),
            WaitForSecondRobotSendThenStop = true,
            RobotScenarioEvents =
            [
                new AgentEvent(
                    1,
                    DateTimeOffset.UtcNow,
                    AgentEventType.StatusChanged,
                    "Synthetic audio heartbeat",
                    1)
            ]
        };
        QsoRobotAgentRunner runner = new(client, TimeProvider.System);
        Stopwatch stopwatch = Stopwatch.StartNew();

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                InitiateCq: true,
                MaximumCqCalls: 2,
                ListenBeforeTransmitSeconds: 0,
                ReplyWaitSeconds: 5));

        Assert.Equal("stop_requested", result.Outcome);
        Assert.Equal(2, client.RobotSendCalls);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(6.5), $"Elapsed: {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task CqPatrolReturnsToReceiveAndStartsAnotherSeriesInsteadOfExiting()
    {
        FakeAgentClient client = new()
        {
            HoldRobotEventsUntilFirstSend = true,
            WaitForSecondRobotSendThenStop = true,
            RobotScenarioEvents =
            [
                new AgentEvent(
                    1,
                    DateTimeOffset.UtcNow,
                    AgentEventType.StatusChanged,
                    "Synthetic audio heartbeat",
                    1)
            ]
        };
        QsoRobotAgentRunner runner = new(client, TimeProvider.System);

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                InitiateCq: true,
                MaximumCqCalls: 1,
                ListenBeforeTransmitSeconds: 0,
                ReplyWaitSeconds: 5,
                ListenBetweenCqCyclesSeconds: 5,
                MaximumTotalTransmissions: 3));

        Assert.Equal("stop_requested", result.Outcome);
        Assert.Equal(2, client.RobotSendCalls);
        Assert.Equal(2, result.Audit.Count);
        Assert.True(client.StopWasCalled);
        Assert.True(client.LeaseWasReleased);
    }

    [Fact]
    public async Task CqPatrolTransmissionLimitDisarmsButKeepsPassiveReceiveActive()
    {
        FakeAgentClient client = new()
        {
            HoldRobotEventsUntilFirstSend = true,
            WaitForSecondRobotSendThenStop = true,
            RobotScenarioEvents =
            [
                new AgentEvent(
                    1,
                    DateTimeOffset.UtcNow,
                    AgentEventType.StatusChanged,
                    "Synthetic audio heartbeat",
                    1)
            ]
        };
        QsoRobotAgentRunner runner = new(client, TimeProvider.System);

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                InitiateCq: true,
                MaximumCqCalls: 1,
                ListenBeforeTransmitSeconds: 0,
                ReplyWaitSeconds: 5,
                ListenBetweenCqCyclesSeconds: 5,
                MaximumTotalTransmissions: 1));

        Assert.Equal("transmission_limit_reached", result.Outcome);
        Assert.False(client.StopWasCalled);
        Assert.True(client.RadioConnected);
        Assert.True(client.AudioMonitoring);
        Assert.True(client.LeaseWasReleased);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CancellingCqDuringWaitOrArmingNeverSends(bool ai, bool cancelOnArm)
    {
        using CancellationTokenSource cancellation = new();
        FakeAgentClient client = new()
        {
            RobotScenarioEvents = [],
            HoldEventStreamOpen = true,
            RobotArmed = cancelOnArm ? cancellation.Cancel : null
        };
        FixedTimeProvider clock = new(DateTimeOffset.UnixEpoch);
        int listenSeconds = cancelOnArm ? 0 : 60;
        Task run = ai
            ? new AiRobotAgentRunner(client, new OfflineDeterministicAiProvider(), new(), clock)
                .RunAsync(new(14_060_000, InitiateCq: true, ListenBeforeTransmitSeconds: listenSeconds), cancellation.Token)
            : new QsoRobotAgentRunner(client, clock)
                .RunAsync(new(14_060_000, InitiateCq: true, ListenBeforeTransmitSeconds: listenSeconds), cancellation.Token);

        if (!cancelOnArm)
        {
            Assert.True(client.AudioMonitoring);
            cancellation.Cancel();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, client.RobotSendCalls);
        Assert.Equal(cancelOnArm, client.RobotWasArmed);
        Assert.True(client.StopWasCalled);
        Assert.True(client.LeaseWasReleased);
    }

    [Fact]
    public async Task CqPatrolSessionTimeoutKeepsConfirmedPassiveReceiveActive()
    {
        FakeAgentClient client = new()
        {
            WaitForSecondRobotSendThenStop = true,
            RobotScenarioEvents =
            [
                new AgentEvent(
                    1,
                    DateTimeOffset.UtcNow,
                    AgentEventType.StatusChanged,
                    "Synthetic audio heartbeat",
                    1)
            ]
        };
        QsoRobotAgentRunner runner = new(client, TimeProvider.System);

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(
                14_060_000,
                SessionDurationSeconds: 30,
                InitiateCq: true,
                ListenBeforeTransmitSeconds: 3_600,
                ListenBetweenCqCyclesSeconds: 5));

        Assert.Equal("session_timeout", result.Outcome);
        Assert.Equal(0, client.RobotSendCalls);
        Assert.False(client.RobotWasArmed);
        Assert.False(client.StopWasCalled);
        Assert.True(client.RadioConnected);
        Assert.True(client.AudioMonitoring);
        Assert.True(client.LeaseWasReleased);
    }

    [Fact]
    public async Task HeadlessRobotIgnoresBufferedDecodeCompletedBeforeTransmitGuard()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(2, epoch.AddSeconds(2), "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(3, epoch.AddSeconds(4), "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(4, epoch.AddSeconds(6), "XX0TEST DE XX1TEST TU 73 SK")
            ],
            RobotCompletionTimes =
            [
                epoch.AddSeconds(3),
                epoch.AddSeconds(5),
                epoch.AddSeconds(7)
            ]
        };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(14_060_000));

        Assert.True(result.Completed);
        Assert.Equal([1L, 3L, 4L], client.RobotSendEventSequences);
    }

    [Fact]
    public async Task HeadlessRobotDoesNotAnswerExchangeFromAnotherStation()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(2, epoch.AddSeconds(2), "XX0TEST DE XX2TEST UR RST 579 BK"),
                CreateDecodedEvent(3, epoch.AddSeconds(3), "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(4, epoch.AddSeconds(4), "XX0TEST DE XX1TEST TU 73 SK")
            ]
        };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(14_060_000));

        Assert.True(result.Completed);
        Assert.Equal([1L, 3L, 4L], client.RobotSendEventSequences);
    }

    [Fact]
    public async Task HeadlessRobotEndsImmediatelyWhenStopEventArrives()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ DE XX1TEST K"),
                new AgentEvent(
                    2,
                    epoch.AddSeconds(2),
                    AgentEventType.StopRequested,
                    "Synthetic STOP",
                    2)
            ]
        };
        QsoRobotAgentRunner runner = new(client, new FixedTimeProvider(epoch));

        QsoRobotAgentRunResult result = await runner.RunAsync(
            new QsoRobotAgentRunOptions(14_060_000));

        Assert.False(result.Completed);
        Assert.Equal("stop_requested", result.Outcome);
        Assert.Single(result.Audit);
        Assert.True(client.StopWasCalled);
        Assert.True(client.LeaseWasReleased);
    }

    [Fact]
    public async Task AgentRobotCommandRequiresExplicitPhraseAndPrintsMetadataOnlyAudit()
    {
        FakeAgentClient client = new()
        {
            PublishRobotScenario = true,
            UseRealtimeRobotTimestamps = true
        };
        StringWriter output = new();

        int exitCode = await AgentCliCommand.RunAsync(
            [
                "agent", "robot", "qso",
                "--frequency-hz", "14060000",
                "--seconds", "60",
                "--confirm", AgentProtocol.QsoRobotArmConfirmation
            ],
            output,
            client);

        string text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("outcome: completed", text, StringComparison.Ordinal);
        Assert.Contains("STOP completed", text, StringComparison.Ordinal);
        Assert.DoesNotContain("XX0TEST", text, StringComparison.Ordinal);
        Assert.DoesNotContain("XX1TEST", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AgentCqRobotCommandUsesExplicitArmAndMetadataOnlyProgress()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        FakeAgentClient client = new()
        {
            HoldRobotEventsUntilFirstSend = true,
            UseRealtimeRobotTimestamps = true,
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, now.AddSeconds(10), "XX0TEST DE XX1TEST K"),
                CreateDecodedEvent(
                    2,
                    now.AddSeconds(20),
                    "XX0TEST DE XX1TEST UR RST 579 579 BK")
            ]
        };
        StringWriter output = new();

        int exitCode = await AgentCliCommand.RunAsync(
            [
                "agent", "robot", "cq",
                "--frequency-hz", "14060000",
                "--seconds", "60",
                "--calls", "2",
                "--quiet-seconds", "0",
                "--reply-seconds", "5",
                "--confirm", AgentProtocol.QsoRobotArmConfirmation
            ],
            output,
            client);

        string result = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("CQ robot", result, StringComparison.Ordinal);
        Assert.Contains("CallCq", result, StringComparison.Ordinal);
        Assert.DoesNotContain("XX0TEST", result, StringComparison.Ordinal);
        Assert.DoesNotContain("XX1TEST", result, StringComparison.Ordinal);
        Assert.Equal(AgentProtocol.MaximumCqRobotMessagesPerArm, client.LastArmRequest?.MaximumMessages);
    }

    [Fact]
    public async Task RobotSendTestUsesOneMessageArmAndAlwaysStops()
    {
        FakeAgentClient client = new();
        StringWriter output = new();

        int exitCode = await AgentCliCommand.RunAsync(
            [
                "agent", "robot", "send-test",
                "--frequency-hz", "14060000",
                "--text", "VVV DE XX0TEST TEST K",
                "--confirm", AgentProtocol.QsoRobotArmConfirmation
            ],
            output,
            client);

        string result = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.True(client.RobotWasArmed);
        Assert.Equal(1, client.RobotSendCalls);
        Assert.True(client.StopWasCalled);
        Assert.True(client.LeaseWasReleased);
        Assert.Contains("audio resumed True", result, StringComparison.Ordinal);
        Assert.DoesNotContain("VVV DE XX0TEST", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HeadlessAiRobotUsesBoundedArmAndCommitsOnlyConfirmedMessages()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "XX0TEST DE XX1TEST HELLO BK"),
                CreateDecodedEvent(2, epoch.AddSeconds(2), "XX0TEST DE XX1TEST WX SUNNY BK")
            ]
        };
        RecordingAiProvider provider = new("TNX FER CALL");
        AiRobotAgentRunner runner = new(
            client,
            provider,
            new AiOperatorDisclosure(),
            new FixedTimeProvider(epoch));

        AiRobotAgentRunResult result = await runner.RunAsync(
            new AiRobotAgentRunOptions(
                14_060_000,
                "XX1TEST",
                MaximumMessages: 2));

        Assert.True(result.Completed);
        Assert.Equal("message_limit_reached", result.Outcome);
        Assert.Equal(2, client.RobotSendCalls);
        Assert.Equal(1, client.LastArmRequest?.MaximumMessages);
        Assert.Empty(provider.Requests[0].History);
        Assert.Equal(2, provider.Requests[1].History.Count);
        Assert.False(client.StopWasCalled);
        Assert.True(client.AudioMonitoring);
        Assert.True(client.RadioConnected);
        Assert.True(client.LeaseWasReleased);
        Assert.False(client.QsoWasLogged);
        Assert.Equal(0, client.AppendQsoLogCalls);
        string audit = string.Join(' ', result.Audit.Select(static item => item.ToString()));
        Assert.DoesNotContain("HELLO", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("TNX FER CALL", audit, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-8)]
    [InlineData(8)]
    public async Task AiRobotAcceptsAgentDecodeWhenDesktopClockIsSkewed(
        int desktopClockOffsetHours)
    {
        DateTimeOffset agentEpoch =
            new(2026, 7, 27, 12, 0, 0, TimeSpan.Zero);
        FakeAgentClient client = new()
        {
            AgentStatusTimestampUtc = agentEpoch,
            RobotScenarioEvents =
            [
                CreateDecodedEvent(
                    1,
                    agentEpoch.AddSeconds(1),
                    "XX0TEST DE XX1TEST HELLO BK"),
                CreateDecodedEvent(
                    2,
                    agentEpoch.AddSeconds(3),
                    "XX0TEST DE XX1TEST WX SUNNY BK")
            ],
            RobotCompletionTimes =
            [
                agentEpoch.AddSeconds(1.5),
                agentEpoch.AddSeconds(3.5)
            ]
        };
        AiRobotAgentRunner runner = new(
            client,
            new RecordingAiProvider("TNX FER CALL"),
            new AiOperatorDisclosure(),
            new FixedTimeProvider(agentEpoch.AddHours(desktopClockOffsetHours)));

        AiRobotAgentRunResult result = await runner.RunAsync(
            new AiRobotAgentRunOptions(
                14_060_000,
                "XX1TEST",
                MaximumMessages: 2));

        Assert.True(result.Completed);
        Assert.Equal("message_limit_reached", result.Outcome);
        Assert.Equal(2, client.RobotSendCalls);
        Assert.Equal(0, client.AppendQsoLogCalls);
    }

    [Fact]
    public async Task AiRobotLogsExactlyOneConfirmedFormalQsoButNotChat()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(
                    1,
                    epoch.AddSeconds(1),
                    "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(
                    2,
                    epoch.AddSeconds(3),
                    "XX0TEST DE XX1TEST TU 73 SK")
            ]
        };
        SequenceAiProvider provider = new(
            "R UR RST 599",
            "TU 73 SK");
        AiRobotAgentRunner runner = new(
            client,
            provider,
            new AiOperatorDisclosure(),
            new FixedTimeProvider(epoch));

        AiRobotAgentRunResult result = await runner.RunAsync(
            new AiRobotAgentRunOptions(
                14_060_000,
                "XX1TEST",
                MaximumMessages: 3,
                CooldownSeconds: 1));

        Assert.True(result.Completed);
        Assert.Equal("formal_qso_completed", result.Outcome);
        Assert.True(client.QsoWasLogged);
        Assert.Equal(1, client.AppendQsoLogCalls);
        Assert.Equal("XX1TEST", client.LastQsoLogRequest?.Callsign);
        Assert.Equal("599", client.LastQsoLogRequest?.RstSent);
        Assert.Equal("579", client.LastQsoLogRequest?.RstReceived);
        Assert.Equal(2, client.RobotSendCalls);
    }

    [Fact]
    public async Task AiRobotAcknowledgesOneRepeatedClosingWithoutDuplicatingAdif()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(
                    1,
                    epoch.AddSeconds(1),
                    "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(
                    2,
                    epoch.AddSeconds(3),
                    "XX0TEST DE XX1TEST TU 73 SK"),
                CreateDecodedEvent(
                    3,
                    epoch.AddSeconds(5),
                    "XX0TEST DE XX1TEST 73 SK")
            ]
        };
        SequenceAiProvider provider = new(
            "R UR RST 599",
            "TU 73 SK",
            "TU 73 SK");
        AiRobotAgentRunner runner = new(
            client,
            provider,
            new AiOperatorDisclosure(),
            new FixedTimeProvider(epoch));

        AiRobotAgentRunResult result = await runner.RunAsync(
            new AiRobotAgentRunOptions(
                14_060_000,
                "XX1TEST",
                MaximumMessages: 3,
                CooldownSeconds: 1));

        Assert.True(result.Completed);
        Assert.Equal("formal_qso_completed", result.Outcome);
        Assert.Equal(3, client.RobotSendCalls);
        Assert.Equal(1, client.AppendQsoLogCalls);
    }

    [Fact]
    public async Task AiRobotSkipsWorkedCallWithoutProviderTxOrLog()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(
                    1,
                    epoch.AddSeconds(1),
                    "XX0TEST DE XX1TEST HELLO BK")
            ],
            WorkedBeforeDecision = new WorkedBeforeResponse(
                CWCopilot.Contracts.WorkedBeforeDecision.WorkedThisBandWithinWindow,
                "XX1TEST",
                "20 m",
                AutomaticReplyAllowed: false,
                LastWorkedAtUtc: epoch.AddHours(-1))
        };
        RecordingAiProvider provider = new("TNX FER CALL");
        AiRobotAgentRunner runner = new(
            client,
            provider,
            new AiOperatorDisclosure(),
            new FixedTimeProvider(epoch));

        AiRobotAgentRunResult result = await runner.RunAsync(
            new AiRobotAgentRunOptions(
                14_060_000,
                "XX1TEST",
                MaximumMessages: 1));

        Assert.False(result.Completed);
        Assert.Equal("event_stream_ended", result.Outcome);
        Assert.Empty(provider.Requests);
        Assert.Equal(0, client.RobotSendCalls);
        Assert.Equal(0, client.AppendQsoLogCalls);
    }

    [Fact]
    public async Task AiRobotCanSelectFirstCqAndReuseDesktopLease()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "CQ CQ DE XX1TEST K")
            ]
        };
        RecordingAiProvider provider = new("TNX FER CALL");
        AiRobotAgentRunner runner = new(
            client,
            provider,
            new AiOperatorDisclosure(),
            new FixedTimeProvider(epoch));

        AiRobotAgentRunResult result = await runner.RunAsync(
            new AiRobotAgentRunOptions(
                14_060_000,
                RemoteCallsign: null,
                MaximumMessages: 1,
                ExistingLeaseToken: "synthetic-secret-token"));

        Assert.True(result.Completed);
        Assert.Equal("message_limit_reached", result.Outcome);
        Assert.Equal(1, client.RobotSendCalls);
        Assert.False(client.LeaseWasAcquired);
        Assert.False(client.LeaseWasReleased);
        Assert.False(client.StopWasCalled);
        Assert.True(client.AudioMonitoring);
        Assert.True(client.RobotWasDisarmed);
        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task AiRobotCanCallCqThenAnswerTheFirstDirectedReply()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            PublishRobotScenario = true,
            HoldRobotEventsUntilFirstSend = true
        };
        RecordingAiProvider provider = new("TNX FER CALL");
        AiRobotAgentRunner runner = new(
            client,
            provider,
            new AiOperatorDisclosure(),
            new FixedTimeProvider(epoch));

        AiRobotAgentRunResult result = await runner.RunAsync(
            new AiRobotAgentRunOptions(
                14_060_000,
                MaximumMessages: 1,
                InitiateCq: true,
                MaximumCqCalls: 2,
                ListenBeforeTransmitSeconds: 0,
                ReplyWaitSeconds: 5,
                ListenBetweenCqCyclesSeconds: 5));

        Assert.True(result.Completed);
        Assert.Equal("message_limit_reached", result.Outcome);
        Assert.Equal(2, client.RobotSendCalls);
        Assert.StartsWith("CQ CQ DE XX0TEST", client.RobotSendTexts[0], StringComparison.Ordinal);
        Assert.Contains("TNX FER CALL", client.RobotSendTexts[1], StringComparison.Ordinal);
        Assert.Equal("local-cq", result.Audit[0].ProviderId);
        Assert.False(result.Audit[0].ProviderCalled);
        Assert.Single(provider.Requests);
        Assert.False(client.StopWasCalled);
        Assert.True(client.AudioMonitoring);
    }

    [Fact]
    public async Task HeadlessAiRobotNeverTransmitsPolicyRejectedReplyAndStillStops()
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents =
            [
                CreateDecodedEvent(1, epoch.AddSeconds(1), "XX0TEST DE XX1TEST HELLO BK")
            ]
        };
        AiRobotAgentRunner runner = new(
            client,
            new RecordingAiProvider("ПРИВЕТ"),
            new AiOperatorDisclosure(),
            new FixedTimeProvider(epoch));

        AiRobotAgentRunResult result = await runner.RunAsync(
            new AiRobotAgentRunOptions(14_060_000, "XX1TEST", MaximumMessages: 1));

        Assert.False(result.Completed);
        Assert.Equal("event_stream_ended", result.Outcome);
        Assert.Equal("unsupported_character", Assert.Single(result.Audit).AiDecision);
        Assert.Equal(0, client.RobotSendCalls);
        Assert.True(client.StopWasCalled);
        Assert.True(client.LeaseWasReleased);
    }

    [Fact]
    public async Task AiRobotCommandRequiresLocalGateAndPrintsMetadataOnlyProgress()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-ai-robot-{Guid.NewGuid():N}");
        try
        {
            AiProviderSettingsStore store = new(Path.Combine(directory, "ai.json"));
            await store.SaveAsync(new AiProviderSettings(
                Enabled: true,
                ProviderId: "offline-deterministic"));
            FakeAgentClient client = new()
            {
                PublishRobotScenario = true,
                UseRealtimeRobotTimestamps = true
            };
            using StringWriter output = new();
            IReadOnlyList<string> args =
            [
                "agent", "robot", "ai",
                "--frequency-hz", "14060000",
                "--remote-call", "XX1TEST",
                "--seconds", "30",
                "--messages", "1",
                "--confirm", AiRobotAgentCommand.Confirmation
            ];

            int exitCode = await AiRobotAgentCommand.RunAsync(
                client,
                args,
                args.Count,
                output,
                persistAudit: false,
                settingsStore: store);

            string text = output.ToString();
            Assert.Equal(0, exitCode);
            Assert.Contains("message_limit_reached", text, StringComparison.Ordinal);
            Assert.Contains("STOP completed", text, StringComparison.Ordinal);
            Assert.DoesNotContain("XX0TEST", text, StringComparison.Ordinal);
            Assert.DoesNotContain("XX1TEST", text, StringComparison.Ordinal);
            Assert.Equal(1, client.RobotSendCalls);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(false, "CQ DE XX1TEST K", 7_030_000)]
    [InlineData(true, "CQ DE XX1TEST K", 7_030_000)]
    [InlineData(false, "CQ DE 5NN K", 14_060_000)]
    [InlineData(true, "CQ DE 5NN K", 14_060_000)]
    [InlineData(false, "CQ TEST DE XX1TEST K", 14_060_000)]
    [InlineData(true, "CQ DX DE XX1TEST K", 14_060_000)]
    public async Task RejectsUnsafeRobotSelection(bool ai, string text, long frequency)
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch;
        FakeAgentClient client = new()
        {
            RobotScenarioEvents = [new(1, epoch.AddSeconds(1), AgentEventType.CwDecoded, "RX", 1,
                new(text, 700, 20, 25, frequency))]
        };
        if (ai)
            await new AiRobotAgentRunner(client, new RecordingAiProvider("TNX FER CALL"), new(), new FixedTimeProvider(epoch))
                .RunAsync(new(14_060_000, MaximumMessages: 1));
        else await new QsoRobotAgentRunner(client, new FixedTimeProvider(epoch)).RunAsync(new(14_060_000));
        Assert.Equal(0, client.RobotSendCalls);
        Assert.False(client.QsoWasLogged);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BusyToneDefersBothCqRobotsBeforeFinalDecode(bool ai)
    {
        FakeAgentClient client = new()
        {
            RobotScenarioEvents = Enumerable.Range(1, 8).Select(i =>
                new AgentEvent(i, DateTimeOffset.UtcNow, AgentEventType.CwReceptionUpdated, "RX", i,
                    CwReception: new([new(700, "", "-", 0.8, true, true, 20)], 700, true))).ToArray(),
            UseRealtimeRobotTimestamps = true,
            RobotScenarioInterEventDelay = TimeSpan.FromMilliseconds(225)
        };
        if (ai)
            await new AiRobotAgentRunner(client, new RecordingAiProvider("TNX FER CALL"), new(), TimeProvider.System)
                .RunAsync(new(14_060_000, InitiateCq: true, ListenBeforeTransmitSeconds: 1));
        else await new QsoRobotAgentRunner(client, TimeProvider.System)
            .RunAsync(new(14_060_000, InitiateCq: true, ListenBeforeTransmitSeconds: 1));
        Assert.Equal(0, client.RobotSendCalls);
    }

    private sealed class RecordingAiProvider(string reply) : IAiConversationProvider
    {
        public string ProviderId => "synthetic-ai";

        public bool UsesNetwork => false;

        public List<AiReplyRequest> Requests { get; } = [];

        public Task<AiProviderReply> GenerateReplyAsync(
            AiReplyRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new AiProviderReply(reply));
        }
    }

    private sealed class SequenceAiProvider(params string[] replies) :
        IAiConversationProvider
    {
        private int _index;

        public string ProviderId => "synthetic-sequence";

        public bool UsesNetwork => false;

        public Task<AiProviderReply> GenerateReplyAsync(
            AiReplyRequest request,
            CancellationToken cancellationToken = default)
        {
            int index = Math.Min(_index++, replies.Length - 1);
            return Task.FromResult(new AiProviderReply(replies[index]));
        }
    }

    private sealed class FakeAgentClient : IAgentApiClient
    {
        private readonly TaskCompletionSource _firstRobotSend =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _secondRobotSend =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _radioConnected;
        private bool _audioMonitoring;

        public bool StopWasCalled { get; private set; }

        public bool RadioConnected => _radioConnected;

        public bool AudioMonitoring => _audioMonitoring;

        public bool RadioConnectWasCalled { get; private set; }

        public bool LeaseWasReleased { get; private set; }

        public bool LeaseWasAcquired { get; private set; }

        public bool PublishRobotScenario { get; init; }

        public bool HoldRobotEventsUntilFirstSend { get; init; }

        public TimeSpan RobotScenarioEventDelay { get; init; }

        public TimeSpan RobotScenarioInterEventDelay { get; init; }

        public Dictionary<long, int>? RobotSendsRequiredBeforeEvent { get; init; }

        public Dictionary<long, TimeSpan>? RobotScenarioDelayBeforeEvent { get; init; }

        public bool WaitForSecondRobotSendThenStop { get; init; }

        public bool HoldEventStreamOpen { get; init; }

        public QsoRobotArmRequest? LastArmRequest { get; private set; }

        public IReadOnlyList<AgentEvent>? RobotScenarioEvents { get; init; }

        public IReadOnlyList<DateTimeOffset>? RobotCompletionTimes { get; init; }

        public bool UseRealtimeRobotTimestamps { get; init; }

        public bool CancelRobotTransmission { get; init; }
        public bool KeepAudioMonitoringAfterRobotTransmission { get; init; }
        public bool DisconnectAfterRobotTransmission { get; init; }
        public bool FailRobotRestore { get; init; }
        public bool RevokeLeaseAfterRobotTransmission { get; init; }
        public Action? RobotArmed { get; init; }
        public Action? RobotTransmissionCompleted { get; init; }
        public int AudioStartCalls { get; private set; }

        public bool RobotWasArmed { get; private set; }

        public bool RobotWasDisarmed { get; private set; }

        public bool QsoWasLogged { get; private set; }

        public int AppendQsoLogCalls { get; private set; }

        public AppendQsoLogRequest? LastQsoLogRequest { get; private set; }

        public DateTimeOffset AgentStatusTimestampUtc { get; init; } =
            DateTimeOffset.UnixEpoch;

        public WorkedBeforeResponse? WorkedBeforeDecision { get; init; }

        public int RobotSendCalls { get; private set; }

        public List<long> RobotSendEventSequences { get; } = [];

        public List<int> RobotSpeeds { get; } = [];
        public List<string> RobotSendTexts { get; } = [];

        private long _currentEventSequence;

        public ConfigureReceiveRequest? LastReceiveConfiguration { get; private set; }

        public Task<AgentHealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new AgentHealthResponse(
                    AgentProtocol.Version,
                    "1.0.0",
                    "Healthy",
                    DateTimeOffset.UnixEpoch,
                    DateTimeOffset.UnixEpoch));

        public Task<AgentStatusResponse> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new AgentStatusResponse(
                    AgentProtocol.Version,
                    Revision: 3,
                    AgentStatusTimestampUtc,
                    AgentRunMode.Manual,
                    AgentActivity.Idle,
                    new AgentRadioStatus(
                        "Synthetic Radio",
                        _radioConnected
                            ? AgentDeviceConnectionState.Connected
                            : AgentDeviceConnectionState.Disconnected,
                        FrequencyHz: _radioConnected
                            ? LastReceiveConfiguration?.FrequencyHz ?? 14_060_000
                            : null,
                        Mode: _radioConnected
                            ? LastReceiveConfiguration?.Mode.ToString() ?? "Cw"
                            : null,
                        IsTransmitting: false,
                        TransmitInterlockEnabled: true,
                        LastError: null),
                    new AgentAudioStatus(
                        _audioMonitoring
                            ? AgentDeviceConnectionState.Connected
                            : AgentDeviceConnectionState.Disconnected,
                        InputDisplayName: null,
                        IsMonitoring: _audioMonitoring,
                        LastError: null),
                    new OperatorLeaseSummary("Synthetic GUI", DateTimeOffset.UnixEpoch)));

        public Task<AgentSettingsResponse> GetSettingsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new AgentSettingsResponse(
                    new AgentOperatorProfile(
                        "XX0TEST",
                        "TESTOP",
                        "TESTVILLE",
                        "AA00AA",
                        "TESTLAND",
                        "SAMPLE CITY"),
                    new AgentHardwareSettings(
                        "Synthetic Radio",
                        "COM999",
                        19_200,
                        "Synthetic USB Audio",
                        HasSavedAudioInput: true,
                        ["20 m"])));

        public Task<AgentLogbookResponse> GetLogbookAsync(
            int limit = 100,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLogbookResponse(0, []));

        public Task<WorkedBeforeResponse> CheckWorkedBeforeAsync(
            CheckWorkedBeforeRequest request,
            string? leaseToken = null,
            CancellationToken cancellationToken = default) =>
            WorkedBeforeDecision is null
                ? Task.FromException<WorkedBeforeResponse>(new NotSupportedException())
                : Task.FromResult(WorkedBeforeDecision);

        public Task<AgentDiagnosticsResponse> GetDiagnosticsAsync(
            int limit = 20,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentDiagnosticsResponse([]));

        public Task<AgentOperatorProfile> UpdateOperatorProfileAsync(
            string leaseToken,
            UpdateOperatorProfileRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new AgentOperatorProfile(
                    request.Callsign,
                    request.Name,
                    request.Qth,
                    request.Locator,
                    request.Country,
                    request.City));

        public Task<AgentHardwareSettings> UpdateTransmitBandsAsync(
            string leaseToken,
            UpdateTransmitBandsRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new AgentHardwareSettings(
                    "Synthetic Radio",
                    "COM999",
                    19_200,
                    "Synthetic USB Audio",
                    HasSavedAudioInput: true,
                    request.BandNames));

        public Task<StopResponse> StopAsync(CancellationToken cancellationToken = default)
        {
            StopWasCalled = true;
            _radioConnected = false;
            _audioMonitoring = false;
            return Task.FromResult(new StopResponse(true, 4, DateTimeOffset.UnixEpoch));
        }

        public Task<QsoRobotArmStatus> GetQsoRobotArmStatusAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateRobotArmStatus());

        public Task<QsoRobotArmStatus> ArmQsoRobotAsync(
            string leaseToken,
            QsoRobotArmRequest request,
            CancellationToken cancellationToken = default)
        {
            RobotWasArmed = true;
            LastArmRequest = request;
            RobotArmed?.Invoke();
            return Task.FromResult(CreateRobotArmStatus());
        }

        public Task<QsoRobotArmStatus> DisarmQsoRobotAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            RobotWasDisarmed = true;
            return Task.FromResult(
                CreateRobotArmStatus() with { IsArmed = false, RemainingMessages = 0 });
        }

        public Task<OperatorLeaseResponse> AcquireLeaseAsync(
            AcquireOperatorLeaseRequest request,
            CancellationToken cancellationToken = default)
        {
            LeaseWasAcquired = true;
            return Task.FromResult(
                new OperatorLeaseResponse(
                    "synthetic-secret-token",
                    request.ClientName,
                    DateTimeOffset.UnixEpoch));
        }

        public Task<OperatorLeaseResponse> RenewLeaseAsync(
            string leaseToken,
            RenewOperatorLeaseRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new OperatorLeaseResponse(
                    leaseToken,
                    "CWCopilot QSO-robot",
                    DateTimeOffset.UnixEpoch.AddSeconds(request.RequestedDurationSeconds)));

        public Task<AgentLogbookEntry> AppendQsoLogAsync(
            string leaseToken,
            AppendQsoLogRequest request,
            CancellationToken cancellationToken = default)
        {
            QsoWasLogged = true;
            AppendQsoLogCalls++;
            LastQsoLogRequest = request;
            return Task.FromResult(
                new AgentLogbookEntry(
                    request.StartedAtUtc,
                    request.Callsign,
                    request.FrequencyHz / 1_000_000m,
                    "CW",
                    request.RstSent,
                    request.RstReceived));
        }

        public Task ReleaseLeaseAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal("synthetic-secret-token", leaseToken);
            LeaseWasReleased = true;
            return Task.CompletedTask;
        }

        public async Task<AgentStatusResponse> ConnectRadioAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal("synthetic-secret-token", leaseToken);
            RadioConnectWasCalled = true;
            _radioConnected = true;
            AgentStatusResponse status = await GetStatusAsync(cancellationToken);
            return status with
            {
                Radio = status.Radio with
                {
                    ConnectionState = AgentDeviceConnectionState.Connected,
                    FrequencyHz = 14_060_000,
                    Mode = "Cw"
                }
            };
        }

        public Task<AgentStatusResponse> RefreshRadioAsync(
            string leaseToken,
            CancellationToken cancellationToken = default) =>
            GetStatusAsync(cancellationToken);

        public async Task<AgentStatusResponse> ConfigureReceiveAsync(
            string leaseToken,
            ConfigureReceiveRequest request,
            CancellationToken cancellationToken = default)
        {
            LastReceiveConfiguration = request;
            AgentStatusResponse status = await GetStatusAsync(cancellationToken);
            return status with
            {
                Radio = status.Radio with
                {
                    ConnectionState = AgentDeviceConnectionState.Connected,
                    FrequencyHz = request.FrequencyHz,
                    Mode = request.Mode.ToString()
                }
            };
        }

        public Task<AgentStatusResponse> DisconnectRadioAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            _radioConnected = false;
            return GetStatusAsync(cancellationToken);
        }

        public Task<SendCwResponse> SendCwAsync(
            string leaseToken,
            SendCwRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new SendCwResponse(
                    Accepted: true,
                    request.Text.Length,
                    request.WordsPerMinute,
                    RadioStateRestored: true,
                    DateTimeOffset.UnixEpoch));

        public Task<SendCwResponse> SendQsoRobotCwAsync(
            string leaseToken,
            SendCwRequest request,
            CancellationToken cancellationToken = default)
        {
            RobotSendCalls++;
            RobotSendTexts.Add(request.Text);
            RobotSpeeds.Add(request.WordsPerMinute);
            _firstRobotSend.TrySetResult();
            if (RobotSendCalls >= 2)
            {
                _secondRobotSend.TrySetResult();
            }
            _audioMonitoring = KeepAudioMonitoringAfterRobotTransmission;
            if (DisconnectAfterRobotTransmission) _radioConnected = false;
            RobotTransmissionCompleted?.Invoke();
            RobotSendEventSequences.Add(_currentEventSequence);
            DateTimeOffset completedAtUtc = RobotCompletionTimes is not null &&
                RobotSendCalls <= RobotCompletionTimes.Count
                ? RobotCompletionTimes[RobotSendCalls - 1]
                : DateTimeOffset.UnixEpoch;
            return Task.FromResult(
                new SendCwResponse(
                    Accepted: !CancelRobotTransmission,
                    request.Text.Length,
                    request.WordsPerMinute,
                    RadioStateRestored: !FailRobotRestore,
                    completedAtUtc));
        }

        public async Task<AgentStatusResponse> StartAudioMonitorAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (RevokeLeaseAfterRobotTransmission && RobotSendCalls > 0)
                throw new HttpRequestException("Synthetic lease revoked", null, System.Net.HttpStatusCode.Unauthorized);
            AudioStartCalls++;
            _audioMonitoring = true;
            AgentStatusResponse status = await GetStatusAsync(cancellationToken);
            return status with
            {
                Activity = AgentActivity.Receiving,
                Audio = status.Audio with
                {
                    ConnectionState = AgentDeviceConnectionState.Connected,
                    IsMonitoring = true
                }
            };
        }

        public Task<AgentStatusResponse> StopAudioMonitorAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            _audioMonitoring = false;
            return GetStatusAsync(cancellationToken);
        }

        public async IAsyncEnumerable<AgentEvent> WatchEventsAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (RobotScenarioEvents is null && !PublishRobotScenario)
            {
                yield break;
            }


            if (HoldRobotEventsUntilFirstSend)
            {
                await _firstRobotSend.Task.WaitAsync(cancellationToken);
            }

            if (RobotScenarioEventDelay > TimeSpan.Zero)
            {
                await Task.Delay(RobotScenarioEventDelay, cancellationToken);
            }

            DateTimeOffset scenarioStart = UseRealtimeRobotTimestamps
                ? DateTimeOffset.UtcNow
                : DateTimeOffset.UnixEpoch;
            IReadOnlyList<AgentEvent> events = RobotScenarioEvents ??
            [
                CreateDecodedEvent(1, scenarioStart.AddSeconds(1), "CQ DE XX1TEST K"),
                CreateDecodedEvent(
                    2,
                    scenarioStart.AddSeconds(2),
                    "XX0TEST DE XX1TEST UR RST 579 BK"),
                CreateDecodedEvent(
                    3,
                    scenarioStart.AddSeconds(3),
                    "XX0TEST DE XX1TEST TU 73 SK")
            ];
            bool firstEvent = true;
            foreach (AgentEvent agentEvent in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (RobotSendsRequiredBeforeEvent?.TryGetValue(
                        agentEvent.Sequence,
                        out int requiredSends) == true)
                {
                    while (RobotSendCalls < requiredSends)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken);
                    }
                }
                if (RobotScenarioDelayBeforeEvent?.TryGetValue(
                        agentEvent.Sequence,
                        out TimeSpan eventDelay) == true)
                {
                    await Task.Delay(eventDelay, cancellationToken);
                }
                if (!firstEvent && RobotScenarioInterEventDelay > TimeSpan.Zero)
                {
                    await Task.Delay(
                        RobotScenarioInterEventDelay,
                        cancellationToken);
                }
                firstEvent = false;
                await Task.Yield();
                _currentEventSequence = agentEvent.Sequence;
                yield return agentEvent;
            }

            if (WaitForSecondRobotSendThenStop)
            {
                await _secondRobotSend.Task.WaitAsync(cancellationToken);
                yield return new AgentEvent(
                    events.Count + 1,
                    DateTimeOffset.UtcNow,
                    AgentEventType.StopRequested,
                    "Synthetic STOP after second CQ",
                    events.Count + 1);
            }
            else if (HoldEventStreamOpen)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
        }

        private static QsoRobotArmStatus CreateRobotArmStatus() => new(
            CapabilityEnabled: true,
            IsArmed: true,
            DateTimeOffset.UnixEpoch.AddMinutes(3),
            FrequencyHz: 14_060_000,
            RfPowerLevel: 13,
            WordsPerMinute: 20,
            RemainingMessages: 3);
    }

    private sealed class FixedTimeProvider(DateTimeOffset value) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => value;
    }

    private sealed class CooldownStoppingProgressSink(RobotSessionControl control) :
        IQsoRobotAgentProgressSink
    {
        public List<string> Stages { get; } = [];

        public ValueTask ReportAsync(
            QsoRobotAgentProgress progress,
            CancellationToken cancellationToken = default)
        {
            Stages.Add(progress.Stage);
            if (progress.Stage == "cooldown")
            {
                control.RequestStopAfterCurrentQso();
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StageStoppingProgressSink(
        RobotSessionControl control,
        string requestAtStage) : IQsoRobotAgentProgressSink
    {
        public List<string> Stages { get; } = [];

        public ValueTask ReportAsync(
            QsoRobotAgentProgress progress,
            CancellationToken cancellationToken = default)
        {
            Stages.Add(progress.Stage);
            if (progress.Stage == requestAtStage)
            {
                control.RequestStopAfterCurrentQso();
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingQsoProgressSink : IQsoRobotAgentProgressSink
    {
        public List<string> Stages { get; } = [];

        public ValueTask ReportAsync(
            QsoRobotAgentProgress progress,
            CancellationToken cancellationToken = default)
        {
            Stages.Add(progress.Stage);
            return ValueTask.CompletedTask;
        }
    }

    private static AgentEvent CreateDecodedEvent(
        long sequence,
        DateTimeOffset timestampUtc,
        string text) =>
        new(
            sequence,
            timestampUtc,
            AgentEventType.CwDecoded,
            "Synthetic decoded event",
            sequence,
            new AgentDecodedCwMessage(text, 700, 18, 20));

    private static AgentEvent CreateStopEvent(
        long sequence,
        DateTimeOffset timestampUtc) =>
        new(
            sequence,
            timestampUtc,
            AgentEventType.StopRequested,
            "Synthetic immediate STOP",
            sequence);
}
