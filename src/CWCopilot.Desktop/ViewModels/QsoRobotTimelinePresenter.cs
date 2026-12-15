using System.Globalization;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.Desktop.ViewModels;

public static class QsoRobotTimelinePresenter
{
    public static AutomationTimelineSnapshot Create(
        string stage,
        int cqCallsSent,
        int maximumCqCalls,
        int cqCycleNumber,
        bool initiateCq,
        int replyWaitSeconds,
        int cycleListenSeconds,
        DateTimeOffset? deadlineUtc,
        DateTimeOffset stageStartedUtc,
        DateTimeOffset nowUtc,
        string? stageDetail = null,
        string? remoteCallsign = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);
        int remainingSeconds = deadlineUtc is DateTimeOffset deadline
            ? Math.Max(0, (int)Math.Ceiling((deadline - nowUtc).TotalSeconds))
            : 0;
        string remaining = FormatDuration(remainingSeconds);
        double progress = CalculateProgress(stageStartedUtc, deadlineUtc, nowUtc);

        return stage switch
        {
            "schedule_waiting" => Snapshot(
                UiText.Get("AutomationWaiting"), UiText.Get("AutomationWaitingDetail"),
                UiText.Format("TimelineRemaining", remaining), progress,
                UiText.Get("AutomationWindowOpens"), UiText.Get("AutomationListenBeforeTx"),
                UiText.Format("TimelineIn", remaining), UiText.Get("ContinueTheQSOScenario"),
                UiText.Get("TheNextStepDependsOnReceivedCWAndRadioState"), UiText.Get("Then")),
            "starting" => Snapshot(
                UiText.Get("PreparingTheRadio"),
                UiText.Get("CheckingCATCWRXUSBAudioAndSafetyInterlocks"),
                UiText.Get("Now"),
                0,
                UiText.Get("OpenContinuousReceive"),
                UiText.Get("AfterAgentConfirmsASafeState"),
                UiText.Get("AfterChecks"),
                initiateCq ? UiText.Get("ObserveTheQuietWindow") : UiText.Get("WaitForAnotherStationSCQ"),
                initiateCq
                    ? UiText.Get("OwnCQIsAllowedOnlyAfterListeningToTheFrequency")
                    : UiText.Get("OwnCallsAreDisabledInThisMode"),
                UiText.Get("Then")),
            "quiet_guard" => Snapshot(
                UiText.Get("ListeningToTheFrequency"),
                UiText.Get("CheckingThatTheFrequencyIsClearBeforeTheFirstCQSeries"),
                UiText.Format("TimelineRemaining", remaining),
                progress,
                UiText.Format("TimelineSendFirstCq", maximumCqCalls),
                UiText.Get("IfNoOtherCallIsReceivedBeforeTheQuietWindowEnds"),
                UiText.Format("TimelineIn", remaining),
                UiText.Get("WaitForAnAddressedReply"),
                UiText.Format(
                    "TimelineReplyWindowOpensAfterCq",
                    FormatDuration(replyWaitSeconds)),
                UiText.Get("AfterTX")),
            "patrol_listening" or "activity_patrol_listening" => Snapshot(
                UiText.Get("Listening"),
                stage == "activity_patrol_listening"
                    ? UiText.Get("ActivityDetectedOnTheFrequencyTheNextCQSeriesIsPostponed")
                    : UiText.Format("TimelinePauseBeforeCqSeries", cqCycleNumber),
                UiText.Format("TimelineRemaining", remaining),
                progress,
                UiText.Format("TimelineSendFirstCq", maximumCqCalls),
                UiText.Get("UnlessAnotherCQOrAnAddressedCallIsReceivedFirst"),
                UiText.Format("TimelineIn", remaining),
                UiText.Get("WaitForAnAddressedReply"),
                UiText.Format(
                    "TimelineAfterCqReplyWindow",
                    FormatDuration(replyWaitSeconds)),
                UiText.Get("AfterTX")),
            "transmitting_cq" => Snapshot(
                UiText.Format(
                    "TimelineTransmittingCq",
                    Math.Min(cqCallsSent + 1, maximumCqCalls),
                    maximumCqCalls),
                UiText.Format("TimelineCqSeriesPhysicalTx", cqCycleNumber),
                UiText.Get("Now"),
                0,
                UiText.Get("ReturnToRX"),
                UiText.Get("AgentWillConfirmTheEndOfTXAndReopenAudioReceive"),
                UiText.Get("ImmediatelyAfterTX"),
                UiText.Get("WaitForAnAddressedReply"),
                UiText.Format("TimelineReplyWindow", FormatDuration(replyWaitSeconds)),
                UiText.Get("AfterRX")),
            "awaiting_reply" when cqCallsSent < maximumCqCalls => Snapshot(
                UiText.Get("AwaitingCqReply"),
                UiText.Get("AnAddressedReplyStartsTheQSOImmediatelyWithoutWaitingForTheTimer"),
                UiText.Format("TimelineRemaining", remaining),
                progress,
                UiText.Format(
                    "TimelineNoReplyNextCq",
                    cqCallsSent + 1,
                    maximumCqCalls),
                UiText.Get("RepeatTheCallInTheCurrentSeries"),
                UiText.Format("TimelineIn", remaining),
                UiText.Get("WaitForAReplyAgain"),
                UiText.Format(
                    "TimelineNextReplyWindow",
                    FormatDuration(replyWaitSeconds)),
                UiText.Get("AfterTX")),
            "awaiting_reply" => Snapshot(
                UiText.Get("WaitingForAReplyToTheLastCQ"),
                UiText.Get("AnAddressedReplyStartsTheQSOImmediatelyWithoutWaitingForTheTimer"),
                UiText.Format("TimelineRemaining", remaining),
                progress,
                UiText.Get("IfThereIsNoReplyListen"),
                UiText.Format("TimelineSeriesEndsWithoutReply", cqCycleNumber),
                UiText.Format("TimelineIn", remaining),
                UiText.Format("TimelinePrepareCqSeries", cqCycleNumber + 1),
                UiText.Format(
                    "TimelineAfterListeningPause",
                    FormatDuration(cycleListenSeconds)),
                UiText.Get("Then")),
            "correspondent_detected" => Snapshot(
                UiText.Get("CorrespondentDetected"),
                UiText.Get("AddressingRecognizedAutomationEnteredTheQSO"),
                UiText.Get("Now"),
                0,
                UiText.Get("TransmitTheReply"),
                UiText.Get("PrepareTheStandardCQReply"),
                UiText.Get("NextEvent"),
                UiText.Get("ContinueTheExchange"),
                UiText.Get("TransmitRSTAndOperatorDetails"),
                UiText.Get("Then")),
            "transmitting_answer" => TransmitSnapshot(
                UiText.Get("TransmittingACQReply"),
                UiText.Get("ReceiveTheCorrespondentSFirstFragment"),
                UiText.Get("AfterTheConfirmedReturnToRX"),
                UiText.Get("PrepareTheExchange"),
                UiText.Get("RSTAndOperatorDetailsWillBePreparedByTheScenario")),
            "transmitting_exchange" => TransmitSnapshot(
                UiText.Get("TransmittingRSTAndOperatorDetails"),
                UiText.Get("ReceiveTheCorrespondentSExchange"),
                UiText.Get("AfterTheConfirmedReturnToRX"),
                UiText.Get("PrepareTheQSOClosing"),
                UiText.Get("AfterRecognizingRSTAndTheCorrespondentSDetails")),
            "awaiting_exchange" or "awaiting_closing" or "phase_retry_waiting" => Snapshot(
                UiText.Get("WaitingForTheCorrespondentSExchange"),
                stage == "awaiting_closing"
                    ? UiText.Get("WaitingForCorrespondentClosing")
                    : UiText.Get("WaitForValidAddressedResponseBeforeRetryLimit"),
                deadlineUtc is null
                    ? UiText.Get("OnEvent")
                    : UiText.Format("TimelineRemaining", remaining),
                progress,
                UiText.Get("RepeatCurrentQsoPhase"),
                UiText.Get("OnlyIfThePhaseTimerExpires"),
                UiText.Format("TimelineIn", remaining),
                UiText.Get("EnterSafeCooldown"),
                UiText.Get("AfterTheConfiguredRetryLimit"),
                UiText.Get("IfExhausted")),
            "phase_retry_transmitting" => TransmitSnapshot(
                UiText.Get("RepeatingCurrentQsoPhase"),
                UiText.Get("ReturnToRX"),
                UiText.Get("AgentWillConfirmTheEndOfTXAndReopenAudioReceive"),
                UiText.Get("WaitForValidAddressedResponseBeforeRetryLimit"),
                UiText.Get("TheSamePhaseDeadlineStartsAgain")),
            "cooldown" => Snapshot(
                UiText.Get("RobotCooldown"),
                ResolveCooldownDetail(stageDetail, remoteCallsign),
                UiText.Format("TimelineRemaining", remaining),
                progress,
                UiText.Get("ReturnToSafeListening"),
                UiText.Get("NoAutomaticTXOccursDuringCooldown"),
                UiText.Format("TimelineIn", remaining),
                initiateCq ? UiText.Get("ObserveTheQuietWindow") : UiText.Get("WaitForAnotherStationSCQ"),
                UiText.Get("TheScenarioRestartsFromListening"),
                UiText.Get("Then")),
            "soft_stop_requested" => Snapshot(
                UiText.Get("StopAfterCurrentQsoRequested"),
                UiText.Get("RobotWillStopAfterCurrentQso"),
                UiText.Get("OnCompletion"),
                progress,
                UiText.Get("CompleteCurrentQso"),
                UiText.Get("NoNewCorrespondentWillBeSelected"),
                UiText.Get("CurrentQso"),
                UiText.Get("ReturnToRX"),
                UiText.Get("AutomaticTXWillBeDisarmed"),
                UiText.Get("Then")),
            "transmitting_closing" => TransmitSnapshot(
                UiText.Get("TransmittingTheQSOClosing"),
                UiText.Get("ConfirmRXAndLogTheQSO"),
                UiText.Get("AgentWillVerifyThatTheRadioReturnedToReceive"),
                initiateCq ? UiText.Get("ReturnToFrequencyPatrol") : UiText.Get("WaitForTheNextCQFromAnotherStation"),
                UiText.Get("TheAutomaticSessionWillContinueInTheSelectedMode")),
            "qso_completed_listening" when initiateCq => Snapshot(
                UiText.Get("QSOLoggedListening"),
                UiText.Format("TimelinePauseBeforeNextCqSeries", cqCycleNumber),
                deadlineUtc is null
                    ? UiText.Get("OnEvent")
                    : UiText.Format("TimelineRemaining", remaining),
                progress,
                UiText.Format("TimelineSendFirstCq", maximumCqCalls),
                UiText.Get("UnlessAnotherCQIsReceivedFirst"),
                deadlineUtc is null
                    ? UiText.Get("AfterTheListeningPause")
                    : UiText.Format("TimelineIn", remaining),
                UiText.Get("WaitForAnAddressedReply"),
                UiText.Format(
                    "TimelineAfterCqReplyWindow",
                    FormatDuration(replyWaitSeconds)),
                UiText.Get("AfterTX")),
            "qso_completed_listening" => PassiveListeningSnapshot(),
            "finished" => Snapshot(
                UiText.Get("AutomaticTXFinished"),
                UiText.Get("TheRadioIsInASafeStatePassiveReceiveIsAvailable"),
                UiText.Get("Finished"),
                100,
                UiText.Get("NoActionsPlanned"),
                UiText.Get("ANewAutomaticSessionRequiresASeparateStart"),
                "—",
                UiText.Get("ContinueDecoding"),
                UiText.Get("ReceivedMessagesRemainInTheOperatorLog"),
                UiText.Get("Passive")),
            "idle" => Snapshot(
                UiText.Get("QSORobotIsNotRunning"),
                UiText.Get("AutomaticTransmissionIsOff"),
                UiText.Get("WaitingToStart"),
                0,
                UiText.Get("StartABoundedSession"),
                UiText.Get("AfterSelectingAStrategyAndConfirmingItsParameters"),
                UiText.Get("OnCommand"),
                initiateCq ? UiText.Get("ListenAndCallCQPeriodically") : UiText.Get("ReplyOnly"),
                UiText.Get("TheSelectedStrategyWillBeUsed"),
                UiText.Get("AfterStart")),
            _ when !initiateCq => PassiveListeningSnapshot(),
            _ => Snapshot(
                UiText.Get("RunningTheAutomaticScenario"),
                stage,
                deadlineUtc is null
                    ? UiText.Get("OnEvent")
                    : UiText.Format("TimelineRemaining", remaining),
                progress,
                UiText.Get("ContinueTheQSOScenario"),
                UiText.Get("TheNextStepDependsOnReceivedCWAndRadioState"),
                UiText.Get("OnEvent"),
                UiText.Get("ReturnToListening"),
                UiText.Get("AfterTheCurrentActionCompletes"),
                UiText.Get("Then"))
        };
    }

    internal static string ResolveCooldownDetail(
        string? detail,
        string? remoteCallsign = null)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return UiText.Get("AutomaticRepliesArePausedToPreventAnImmediateRepeat");
        }

        string[] parts = detail.Split('|', StringSplitOptions.TrimEntries);
        if (parts.Length >= 2 &&
            parts[0].Equals("phase_retry_exhausted", StringComparison.Ordinal))
        {
            return parts[1] switch
            {
                "AwaitingExchange" =>
                    UiText.Get("CooldownExchangeRetriesExhausted"),
                "AwaitingClosing" =>
                    UiText.Get("CooldownClosingRetriesExhausted"),
                _ => UiText.Get("CooldownQsoRetriesExhausted")
            };
        }

        if (parts[0].Equals("worked_before_skipped", StringComparison.Ordinal))
        {
            string callsign = string.IsNullOrWhiteSpace(remoteCallsign)
                ? UiText.Get("AutomaticCorrespondent")
                : remoteCallsign;
            string band = parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2])
                ? parts[2]
                : UiText.Get("UnknownBand");
            return UiText.Format("CooldownDuplicatePrevented", callsign, band);
        }

        if (parts[0].Equals("qso_completed", StringComparison.Ordinal))
        {
            return UiText.Get("CooldownAfterSuccessfulQso");
        }

        return UiText.Get("AutomaticRepliesArePausedToPreventAnImmediateRepeat");
    }

    private static AutomationTimelineSnapshot PassiveListeningSnapshot() => Snapshot(
        UiText.Get("Listening"),
        UiText.Get("WaitingForAnotherStationSCQOrAnAddressedCallOwnCQ"),
        UiText.Get("NoTimer"),
        0,
        UiText.Get("ReplyToTheReceivedCQ"),
        UiText.Get("AReplyWillBePreparedImmediatelyAfterConfidentDecodingAndAddressingValidation"),
        UiText.Get("OnEvent"),
        UiText.Get("ConductAStandardQSO"),
        UiText.Get("RSTOperatorDetailsClosingAndADIFLogging"),
        UiText.Get("Then"));

    private static AutomationTimelineSnapshot TransmitSnapshot(
        string currentTitle,
        string nextTitle,
        string nextDetail,
        string followingTitle,
        string followingDetail) => Snapshot(
            currentTitle,
            UiText.Get("AgentControlsThePhysicalTransmissionAndReturnToRX"),
            UiText.Get("Now"),
            0,
            nextTitle,
            nextDetail,
            UiText.Get("ImmediatelyAfterTX"),
            followingTitle,
            followingDetail,
            UiText.Get("Then"));

    private static AutomationTimelineSnapshot Snapshot(
        string currentTitle,
        string currentDetail,
        string currentTiming,
        double progress,
        string nextTitle,
        string nextDetail,
        string nextTiming,
        string followingTitle,
        string followingDetail,
        string followingTiming) => new(
            UiLocalizer.Translate(currentTitle),
            UiLocalizer.Translate(currentDetail),
            UiLocalizer.Translate(currentTiming),
            Math.Clamp(progress, 0, 100),
            UiLocalizer.Translate(nextTitle),
            UiLocalizer.Translate(nextDetail),
            UiLocalizer.Translate(nextTiming),
            UiLocalizer.Translate(followingTitle),
            UiLocalizer.Translate(followingDetail),
            UiLocalizer.Translate(followingTiming));

    private static double CalculateProgress(
        DateTimeOffset stageStartedUtc,
        DateTimeOffset? deadlineUtc,
        DateTimeOffset nowUtc)
    {
        if (deadlineUtc is not DateTimeOffset deadline || deadline <= stageStartedUtc)
        {
            return 0;
        }

        double total = (deadline - stageStartedUtc).TotalSeconds;
        double elapsed = (nowUtc - stageStartedUtc).TotalSeconds;
        return Math.Clamp(elapsed * 100d / total, 0, 100);
    }

    internal static string FormatDuration(int totalSeconds)
    {
        TimeSpan duration = TimeSpan.FromSeconds(Math.Max(0, totalSeconds));
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : duration.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }
}
