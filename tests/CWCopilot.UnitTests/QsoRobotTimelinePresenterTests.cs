using System.Globalization;
using System.Text.RegularExpressions;
using CWCopilot.Desktop.ViewModels;

namespace CWCopilot.UnitTests;

public sealed class QsoRobotTimelinePresenterTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 2, 3, 11, 5, 6, TimeSpan.Zero);

    [Fact]
    public void AwaitingReplyShowsExactCountdownAndScheduledRepeat()
    {
        using RussianTextScope language = new();
        AutomationTimelineSnapshot snapshot = QsoRobotTimelinePresenter.Create(
            "awaiting_reply",
            cqCallsSent: 1,
            maximumCqCalls: 3,
            cqCycleNumber: 2,
            initiateCq: true,
            replyWaitSeconds: 25,
            cycleListenSeconds: 300,
            deadlineUtc: Now.AddSeconds(20),
            stageStartedUtc: Now.AddSeconds(-5),
            nowUtc: Now);

        Assert.Equal("Ожидание ответа на CQ", snapshot.CurrentTitle);
        Assert.Equal("ещё 0:20", snapshot.CurrentTiming);
        Assert.Equal("Если ответа нет — CQ 2/3", snapshot.NextTitle);
        Assert.Equal("через 0:20", snapshot.NextTiming);
        Assert.Equal(20, snapshot.CurrentProgressPercent, precision: 3);
    }

    [Fact]
    public void LastCqShowsReturnToListeningAndNextCycle()
    {
        using RussianTextScope language = new();
        AutomationTimelineSnapshot snapshot = QsoRobotTimelinePresenter.Create(
            "awaiting_reply",
            cqCallsSent: 3,
            maximumCqCalls: 3,
            cqCycleNumber: 4,
            initiateCq: true,
            replyWaitSeconds: 25,
            cycleListenSeconds: 300,
            deadlineUtc: Now.AddSeconds(10),
            stageStartedUtc: Now.AddSeconds(-15),
            nowUtc: Now);

        Assert.Equal("Если ответа нет — слушать эфир", snapshot.NextTitle);
        Assert.Contains("серию CQ 5", snapshot.FollowingTitle, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("5:00", snapshot.FollowingDetail, StringComparison.Ordinal);
    }

    [Fact]
    public void PassiveListeningDoesNotInventCountdown()
    {
        using RussianTextScope language = new();
        AutomationTimelineSnapshot snapshot = QsoRobotTimelinePresenter.Create(
            "qso_completed_listening",
            cqCallsSent: 0,
            maximumCqCalls: 3,
            cqCycleNumber: 2,
            initiateCq: false,
            replyWaitSeconds: 25,
            cycleListenSeconds: 300,
            deadlineUtc: null,
            stageStartedUtc: Now,
            nowUtc: Now);

        Assert.Equal("Слушаю эфир", snapshot.CurrentTitle);
        Assert.Equal("без таймера", snapshot.CurrentTiming);
        Assert.Equal("Ответить на принятый CQ", snapshot.NextTitle);
        Assert.Equal("по событию", snapshot.NextTiming);
    }

    [Fact]
    public void TransmittingStageUsesHardwareEventInsteadOfFalseTimer()
    {
        using RussianTextScope language = new();
        AutomationTimelineSnapshot snapshot = QsoRobotTimelinePresenter.Create(
            "transmitting_cq",
            cqCallsSent: 0,
            maximumCqCalls: 3,
            cqCycleNumber: 1,
            initiateCq: true,
            replyWaitSeconds: 25,
            cycleListenSeconds: 300,
            deadlineUtc: null,
            stageStartedUtc: Now,
            nowUtc: Now);

        Assert.Equal("Передаю CQ 1/3", snapshot.CurrentTitle);
        Assert.Equal("Вернуться в RX", snapshot.NextTitle);
        Assert.Equal("сразу после TX", snapshot.NextTiming);
        Assert.Equal(0, snapshot.CurrentProgressPercent);
    }

    [Fact]
    public void PhaseRetryWaitingUsesLocalizedOperatorText()
    {
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo("ru");
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;

            AutomationTimelineSnapshot snapshot = QsoRobotTimelinePresenter.Create(
                "phase_retry_waiting",
                cqCallsSent: 0,
                maximumCqCalls: 3,
                cqCycleNumber: 1,
                initiateCq: false,
                replyWaitSeconds: 25,
                cycleListenSeconds: 300,
                deadlineUtc: Now.AddSeconds(20),
                stageStartedUtc: Now.AddSeconds(-5),
                nowUtc: Now);

            Assert.Equal(
                "Ждать корректный адресованный ответ в пределах ограниченного числа повторов.",
                snapshot.CurrentDetail);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(
        "phase_retry_exhausted|AwaitingExchange",
        "После всех повторов не получен адресованный обмен")]
    [InlineData(
        "phase_retry_exhausted|AwaitingClosing",
        "После всех повторов не получено адресованное подтверждение завершения QSO")]
    public void CooldownExplainsWhichQsoPhaseExhaustedItsRetries(
        string detail,
        string expected)
    {
        using RussianTextScope language = new();
        AutomationTimelineSnapshot snapshot = QsoRobotTimelinePresenter.Create(
            "cooldown",
            cqCallsSent: 0,
            maximumCqCalls: 3,
            cqCycleNumber: 1,
            initiateCq: false,
            replyWaitSeconds: 25,
            cycleListenSeconds: 300,
            deadlineUtc: Now.AddSeconds(20),
            stageStartedUtc: Now.AddSeconds(-5),
            nowUtc: Now,
            stageDetail: detail);

        Assert.Contains(expected, snapshot.CurrentDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("phase_retry", snapshot.CurrentDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("Awaiting", snapshot.CurrentDetail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "phase_retry_exhausted|AwaitingExchange")]
    [InlineData("en", "phase_retry_exhausted|AwaitingClosing")]
    [InlineData("de", "phase_retry_exhausted|AwaitingExchange")]
    [InlineData("de", "phase_retry_exhausted|AwaitingClosing")]
    [InlineData("en", "worked_before_skipped|WorkedThisBandWithinWindow|20 m")]
    [InlineData("de", "qso_completed")]
    public void CooldownReasonIsLocalizedAndNeverLeaksProtocolCodes(
        string cultureName,
        string detail)
    {
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;

            AutomationTimelineSnapshot snapshot = QsoRobotTimelinePresenter.Create(
                "cooldown",
                cqCallsSent: 0,
                maximumCqCalls: 3,
                cqCycleNumber: 1,
                initiateCq: false,
                replyWaitSeconds: 25,
                cycleListenSeconds: 300,
                deadlineUtc: Now.AddSeconds(20),
                stageStartedUtc: Now.AddSeconds(-5),
                nowUtc: Now,
                stageDetail: detail,
                remoteCallsign: "XX1TEST");

            Assert.DoesNotContain("phase_retry", snapshot.CurrentDetail, StringComparison.Ordinal);
            Assert.DoesNotContain("Awaiting", snapshot.CurrentDetail, StringComparison.Ordinal);
            Assert.DoesNotContain("worked_before", snapshot.CurrentDetail, StringComparison.Ordinal);
            Assert.DoesNotContain("qso_completed", snapshot.CurrentDetail, StringComparison.Ordinal);
            Assert.DoesNotMatch("[А-Яа-яЁё]", snapshot.CurrentDetail);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryAutomationStageIsFreeOfRussianUiText(string cultureName)
    {
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
            string[] stages =
            [
                "starting",
                "listening",
                "quiet_guard",
                "patrol_listening",
                "activity_patrol_listening",
                "transmitting_cq",
                "awaiting_reply",
                "correspondent_detected",
                "transmitting_answer",
                "transmitting_exchange",
                "awaiting_exchange",
                "awaiting_closing",
                "awaiting_remote_exchange",
                "phase_retry_waiting",
                "phase_retry_transmitting",
                "cooldown",
                "soft_stop_requested",
                "transmitting_closing",
                "qso_completed_listening",
                "finished",
                "idle"
            ];
            List<string> untranslated = [];
            foreach (string stage in stages)
            {
                AutomationTimelineSnapshot snapshot = QsoRobotTimelinePresenter.Create(
                    stage,
                    cqCallsSent: stage == "awaiting_reply" ? 3 : 1,
                    maximumCqCalls: 3,
                    cqCycleNumber: 2,
                    initiateCq: true,
                    replyWaitSeconds: 25,
                    cycleListenSeconds: 300,
                    deadlineUtc: Now.AddSeconds(20),
                    stageStartedUtc: Now.AddSeconds(-5),
                    nowUtc: Now);
                foreach (string text in new[]
                {
                    snapshot.CurrentTitle,
                    snapshot.CurrentDetail,
                    snapshot.CurrentTiming,
                    snapshot.NextTitle,
                    snapshot.NextDetail,
                    snapshot.NextTiming,
                    snapshot.FollowingTitle,
                    snapshot.FollowingDetail,
                    snapshot.FollowingTiming
                })
                {
                    if (Regex.IsMatch(text, "[А-Яа-яЁё]"))
                    {
                        untranslated.Add($"{stage}: {text}");
                    }
                }
            }

            Assert.True(
                untranslated.Count == 0,
                "Untranslated automation text:" + Environment.NewLine +
                string.Join(Environment.NewLine, untranslated));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previous;
        }
    }
}
