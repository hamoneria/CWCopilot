using CWCopilot.Agent.Client;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Runtime.Qso;

public sealed class QsoRobotAgentRunner(
    IAgentApiClient agent,
    TimeProvider timeProvider,
    IQsoRobotAgentAuditSink? auditSink = null,
    IQsoRobotAgentProgressSink? progressSink = null,
    RobotSessionControl? sessionControl = null,
    StandardQsoAssistant? continuingSession = null,
    IRobotAutomationPolicy? automationPolicy = null,
    bool stopHandledByHost = false,
    bool requireContinuousReceive = false)
{
    public StandardQsoAssistant? Session { get; private set; }
    public DateTimeOffset? QsoStartedAtUtc { get; private set; }
    private const int MaximumReceiveBufferCharacters = 600;
    private const int LeaseRenewIntervalSeconds = 120;
    private const int RollingArmDurationSeconds = 290;
    private static readonly TimeSpan ReceiveGuardAfterTransmit = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan ArmRenewMargin = TimeSpan.FromSeconds(5);
    private readonly RobotSessionControl _sessionControl =
        sessionControl ?? new RobotSessionControl();

    public async Task<QsoRobotAgentRunResult> RunAsync(
        QsoRobotAgentRunOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
        DateTimeOffset startedAtUtc = timeProvider.GetUtcNow();
        string workedBeforeSessionId = $"qso-robot-{Guid.NewGuid():N}";
        DateTimeOffset qsoStartedAtUtc = options.QsoStartedAtUtc ?? startedAtUtc;
        QsoStartedAtUtc = qsoStartedAtUtc;
        using CancellationTokenSource sessionTimeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sessionTimeout.CancelAfter(TimeSpan.FromSeconds(options.SessionDurationSeconds));
        string? leaseToken = options.ExistingLeaseToken;
        bool ownsLease = leaseToken is null;
        List<QsoRobotAgentAuditEvent> audit = [];
        StandardQsoAssistant? assistant = null;
        string receiveBuffer = string.Empty;
        CwReceiveGuard reception = new(options.FrequencyHz);
        DateTimeOffset acceptDecodedAfterUtc = DateTimeOffset.MinValue;
        long lastObservedEventSequence = 0;
        DateTimeOffset leaseRenewAtUtc = startedAtUtc.AddSeconds(LeaseRenewIntervalSeconds);
        DateTimeOffset armExpiresAtUtc = DateTimeOffset.MinValue;
        int armMessagesRemaining = 0;
        bool receiveMonitoringConfirmed = false;
        bool preserveReceiveAfterExit = false;
        string? reservedCallsign = null;

        try
        {
            AgentSettingsResponse settings = await agent.GetSettingsAsync(sessionTimeout.Token)
                .ConfigureAwait(false);
            if (settings.Operator is null)
            {
                throw new InvalidOperationException("The operator profile is not configured.");
            }

            OperatorProfile profile = new(
                settings.Operator.Callsign,
                settings.Operator.Name,
                settings.Operator.Qth,
                settings.Operator.Locator,
                settings.Operator.Country,
                settings.Operator.City);
            AgentLogbookResponse logbook = await agent.GetLogbookAsync(
                    limit: 500,
                    sessionTimeout.Token)
                .ConfigureAwait(false);
            WorkedBeforePolicy workedBefore = new(
                logbook.Entries,
                timeProvider,
                TimeSpan.FromHours(options.WorkedBeforeWindowHours));
            assistant = continuingSession ?? new StandardQsoAssistant(profile, requireTurnEnd: true);
            if (assistant.ExportState().Operator != profile)
                throw new InvalidOperationException("Профиль оператора изменился после приостановки QSO. Начните новую сессию.");
            Session = assistant;
            if (ownsLease)
            {
                OperatorLeaseResponse lease = await agent.AcquireLeaseAsync(
                        new AcquireOperatorLeaseRequest(
                            "CWCopilot QSO-robot",
                            OperatorLeaseManagerMaximumDurationSeconds),
                        sessionTimeout.Token)
                    .ConfigureAwait(false);
                leaseToken = lease.LeaseToken;
            }
            else
            {
                await agent.RenewLeaseAsync(
                        leaseToken!,
                        new RenewOperatorLeaseRequest(
                            OperatorLeaseManagerMaximumDurationSeconds),
                        sessionTimeout.Token)
                    .ConfigureAwait(false);
            }

            if (leaseToken is null)
            {
                throw new InvalidOperationException("Operator lease token was not acquired.");
            }

            AgentStatusResponse monitoring = await RobotReceiveContinuation.PrepareAsync(
                agent, leaseToken, options.FrequencyHz, requireContinuousReceive, sessionTimeout.Token).ConfigureAwait(false);
            if (!monitoring.Audio.IsMonitoring)
            {
                throw new InvalidOperationException("QSO robot USB audio receive is not running.");
            }
            // This timestamp is produced by the Agent. Comparing later Agent
            // events with it does not require synchronized Desktop/Agent clocks.
            acceptDecodedAfterUtc = monitoring.TimestampUtc;
            receiveMonitoringConfirmed = true;

            QsoRobotArmStatus capability = await agent
                .GetQsoRobotArmStatusAsync(sessionTimeout.Token)
                .ConfigureAwait(false);
            if (!capability.CapabilityEnabled)
            {
                throw new InvalidOperationException("The Agent does not allow QSO robot automatic TX.");
            }

            int oneShotTransmissionBudget = Math.Min(
                options.MaximumTotalTransmissions,
                AgentProtocol.MaximumStandardQsoRobotMessagesPerArm +
                (options.MaximumPhaseRetries * 2));
            QsoRobotSafetyPolicy policy = new(
                new QsoRobotSafetyOptions
                {
                    OperatorEnabled = true,
                    AgentAutomaticTransmitCapabilityEnabled = true,
                    MaximumRfPowerLevel = options.RfPowerLevel,
                    MaximumAttemptsPerQso = options.InitiateCq || options.ContinueAfterCompletedQso
                        ? options.MaximumTotalTransmissions
                        : oneShotTransmissionBudget,
                    MaximumSessionDuration = TimeSpan.FromSeconds(options.SessionDurationSeconds)
                });

            async Task RenewLeaseAsync()
            {
                await agent.RenewLeaseAsync(
                        leaseToken,
                        new RenewOperatorLeaseRequest(OperatorLeaseManagerMaximumDurationSeconds),
                        sessionTimeout.Token)
                    .ConfigureAwait(false);
                leaseRenewAtUtc = timeProvider.GetUtcNow().AddSeconds(LeaseRenewIntervalSeconds);
            }

            int currentSpeed = options.WordsPerMinute;
            async Task EnsureArmAsync(TimeSpan plannedDuration)
            {
                DateTimeOffset now = timeProvider.GetUtcNow();
                if (armMessagesRemaining > 0 &&
                    armExpiresAtUtc > now + plannedDuration + ArmRenewMargin)
                {
                    return;
                }

                await RenewLeaseAsync().ConfigureAwait(false);
                int remainingSessionSeconds = (int)Math.Ceiling(
                    (startedAtUtc.AddSeconds(options.SessionDurationSeconds) - now).TotalSeconds);
                int armDurationSeconds = Math.Clamp(
                    remainingSessionSeconds,
                    10,
                    RollingArmDurationSeconds);
                int sessionTransmissionsRemaining = options.InitiateCq ||
                    options.ContinueAfterCompletedQso
                    ? options.MaximumTotalTransmissions - audit.Count
                    : oneShotTransmissionBudget - audit.Count;
                int maximumMessages = Math.Min(
                    options.InitiateCq || options.ContinueAfterCompletedQso
                        ? AgentProtocol.MaximumCqRobotMessagesPerArm
                        : AgentProtocol.MaximumStandardQsoRobotMessagesPerArm,
                    sessionTransmissionsRemaining);
                if (maximumMessages <= 0)
                {
                    throw new InvalidOperationException(
                        "The total QSO robot automatic transmission limit is exhausted.");
                }

                QsoRobotArmStatus arm = await agent.ArmQsoRobotAsync(
                        leaseToken,
                        new QsoRobotArmRequest(
                            AgentProtocol.QsoRobotArmConfirmation,
                            options.FrequencyHz,
                            options.RfPowerLevel,
                            currentSpeed,
                            armDurationSeconds,
                            maximumMessages),
                        sessionTimeout.Token)
                    .ConfigureAwait(false);
                if (!arm.CapabilityEnabled || !arm.IsArmed || arm.RemainingMessages <= 0)
                {
                    throw new InvalidOperationException(
                        "The Agent did not confirm the QSO robot arm.");
                }

                armExpiresAtUtc = arm.ExpiresAtUtc ?? now.AddSeconds(armDurationSeconds);
                armMessagesRemaining = arm.RemainingMessages;
            }

            async Task<(bool Success, string? Failure, DateTimeOffset CompletedAtUtc)> SendAsync(
                QsoSuggestion suggestion,
                DateTimeOffset evaluatedAtUtc,
                bool confirmAssistant = true)
            {
                _sessionControl.HandoffToken.ThrowIfCancellationRequested();
                int timingSeed = HumanizedCwKeyingPlanner.DeriveSeed(
                    options.TimingSeed,
                    audit.Count + 1);
                MorseKeyingPlan plan = HumanizedCwKeyingPlanner.Create(
                    suggestion.Text,
                    currentSpeed,
                    options.HumanizedTiming,
                    timingSeed);
                if (automationPolicy is not null)
                    await automationPolicy.BeforeTransmitAsync(plan.TotalDuration, sessionTimeout.Token).ConfigureAwait(false);
                AgentStatusResponse readyStatus = await agent.GetStatusAsync(sessionTimeout.Token)
                    .ConfigureAwait(false);
                bool radioReady =
                    readyStatus.Radio.ConnectionState == AgentDeviceConnectionState.Connected &&
                    readyStatus.Radio.FrequencyHz == options.FrequencyHz &&
                    !readyStatus.Radio.IsTransmitting &&
                    string.Equals(
                        readyStatus.Radio.Mode,
                        AgentRadioMode.Cw.ToString(),
                        StringComparison.OrdinalIgnoreCase);
                bool receivePipelineHealthy =
                    readyStatus.Audio.ConnectionState == AgentDeviceConnectionState.Connected &&
                    readyStatus.Audio.IsMonitoring;
                QsoRobotPolicyDecision decision = policy.Evaluate(
                    new QsoRobotTransmitContext(
                        evaluatedAtUtc,
                        options.FrequencyHz,
                        options.RfPowerLevel,
                        plan.Text.Length,
                        plan.TotalDuration,
                        audit.Count,
                        evaluatedAtUtc - startedAtUtc,
                        OperatorProfileConfigured: true,
                        RadioReady: radioReady,
                        ReceivePipelineHealthy: receivePipelineHealthy,
                        StopRequested: false));
                if (!decision.Allowed)
                {
                    return (false, decision.Code, evaluatedAtUtc);
                }

                await EnsureArmAsync(plan.TotalDuration).ConfigureAwait(false);

                receiveMonitoringConfirmed = false;
                _sessionControl.HandoffToken.ThrowIfCancellationRequested();
                sessionTimeout.Token.ThrowIfCancellationRequested();
                SendCwResponse sent = await agent.SendQsoRobotCwAsync(
                        leaseToken,
                        new SendCwRequest(
                            plan.Text,
                            currentSpeed,
                            options.FrequencyHz,
                            options.RfPowerLevel,
                            AgentProtocol.QsoRobotCwConfirmation,
                            options.HumanizedTiming,
                            timingSeed),
                        sessionTimeout.Token)
                    .ConfigureAwait(false);
                armMessagesRemaining = Math.Max(0, armMessagesRemaining - 1);
                QsoRobotAgentAuditEvent auditEvent = new(
                    audit.Count + 1,
                    suggestion.Kind,
                    plan.Text.Length,
                    plan.TotalDuration.TotalSeconds,
                    decision.Code,
                    sent.Accepted,
                    sent.RadioStateRestored,
                    options.FrequencyHz);
                audit.Add(auditEvent);
                if (auditSink is not null)
                {
                    await auditSink.AppendEventAsync(auditEvent, CancellationToken.None)
                        .ConfigureAwait(false);
                }

                if (!sent.Accepted)
                {
                    return (
                        false,
                        sent.RadioStateRestored
                            ? "transmission_cancelled"
                            : "radio_restore_not_confirmed",
                        sent.CompletedAtUtc);
                }

                if (!sent.RadioStateRestored)
                {
                    return (false, "radio_restore_not_confirmed", sent.CompletedAtUtc);
                }

                if (confirmAssistant)
                {
                    assistant.ConfirmSent(suggestion);
                }
                // Send completion and decoded-event timestamps share the Agent
                // clock and are therefore safe to compare across a remote link.
                DateTimeOffset completedAtUtc = sent.CompletedAtUtc;
                acceptDecodedAfterUtc = completedAtUtc + ReceiveGuardAfterTransmit;
                receiveMonitoringConfirmed = await RobotReceiveContinuation.ConfirmAsync(
                    agent, leaseToken, sessionTimeout.Token).ConfigureAwait(false);
                if (!receiveMonitoringConfirmed)
                    return (false, "audio_resume_failed", completedAtUtc);

                return (true, null, completedAtUtc);
            }

            int cqCallsSent = 0;
            int cqCycleNumber = 1;
            DateTimeOffset? cqDeadlineUtc = options.InitiateCq && assistant.RemoteCallsign is null
                ? timeProvider.GetUtcNow().AddSeconds(options.ListenBeforeTransmitSeconds)
                : null;
            DateTimeOffset? phaseDeadlineUtc = null;
            DateTimeOffset? cooldownDeadlineUtc = null;
            QsoSuggestion? retrySuggestion = null;
            int phaseRetryCount = 0;
            string? cooldownReason = null;
            bool softStopObserved = false;
            if (assistant.RemoteCallsign is { } resumedCall)
            {
                if (automationPolicy?.AllowsCorrespondent(resumedCall) == false)
                    return new(false, "correspondent_excluded", assistant.Phase, audit.AsReadOnly());
                try
                {
                    WorkedBeforeResponse decision = await agent.CheckWorkedBeforeAsync(new(resumedCall, options.FrequencyHz,
                        options.WorkedBeforeWindowHours, workedBeforeSessionId, ReservationSeconds: Math.Min(120, options.SessionDurationSeconds),
                        ReservationAction: WorkedReservationAction.Acquire, Scope: options.RepeatScope), leaseToken, sessionTimeout.Token)
                        .ConfigureAwait(false);
                    if (!decision.AutomaticReplyAllowed || !decision.Reserved)
                        return new(false, "worked_before_skipped", assistant.Phase, audit.AsReadOnly());
                    reservedCallsign = decision.NormalizedCallsign;
                }
                catch (NotSupportedException)
                {
                    if (workedBefore.Evaluate(resumedCall, options.FrequencyHz).IsWorkedBefore)
                        return new(false, "worked_before_skipped", assistant.Phase, audit.AsReadOnly());
                }
            }
            if (assistant.PendingSuggestion is { } pending)
            {
                if (!assistant.MatchesPendingPurpose(pending.Text))
                    return new(false, "invalid_pending_reply", assistant.Phase, audit.AsReadOnly());
                await ReportProgressAsync("transmitting_exchange", cqCallsSent, options, null,
                    sessionTimeout.Token, pending.Kind, pending.Text,
                    remoteCallsign: assistant.RemoteCallsign).ConfigureAwait(false);
                var resumed = await SendAsync(pending, timeProvider.GetUtcNow()).ConfigureAwait(false);
                if (!resumed.Success) return new(false, resumed.Failure!, assistant.Phase, audit.AsReadOnly());
                if (assistant.Phase == QsoPhase.Completed)
                {
                    await agent.AppendQsoLogAsync(leaseToken, new AppendQsoLogRequest(
                        qsoStartedAtUtc, pending.RemoteCallsign, options.FrequencyHz,
                        assistant.SentRst, assistant.ReceivedRst), sessionTimeout.Token).ConfigureAwait(false);
                    preserveReceiveAfterExit = true;
                    return new(true, "qso_completed", assistant.Phase, audit.AsReadOnly());
                }
                retrySuggestion = pending;
            }
            if (assistant.RemoteCallsign is not null && assistant.Phase != QsoPhase.Completed)
                phaseDeadlineUtc = timeProvider.GetUtcNow().AddSeconds(options.ExchangeTimeoutSeconds);
            async Task ReportSoftStopRequestedIfNeededAsync()
            {
                if (softStopObserved ||
                    !_sessionControl.StopAfterCurrentQsoRequested)
                {
                    return;
                }

                softStopObserved = true;
                await ReportProgressAsync(
                        "soft_stop_requested",
                        cqCallsSent,
                        options,
                        null,
                        sessionTimeout.Token,
                        cqCycleNumber: cqCycleNumber,
                        totalTransmissions: audit.Count,
                        remoteCallsign: assistant.RemoteCallsign)
                    .ConfigureAwait(false);
            }
            if (cqDeadlineUtc.HasValue)
            {
                await ReportProgressAsync(
                        "quiet_guard",
                        cqCallsSent,
                        options,
                        cqDeadlineUtc,
                        sessionTimeout.Token,
                        cqCycleNumber: cqCycleNumber,
                        totalTransmissions: audit.Count)
                    .ConfigureAwait(false);
            }
            else
            {
                await ReportProgressAsync(
                        "listening",
                        cqCallsSent,
                        options,
                        null,
                        sessionTimeout.Token,
                        cqCycleNumber: cqCycleNumber,
                        totalTransmissions: audit.Count)
                    .ConfigureAwait(false);
            }

            using CancellationTokenSource eventStreamCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(sessionTimeout.Token);
            await using IAsyncEnumerator<AgentEvent> events = agent
                .WatchRobotEventsAsync(acceptDecodedAfterUtc, eventStreamCancellation.Token)
                .GetAsyncEnumerator(eventStreamCancellation.Token);
            Task<bool> moveNext = events.MoveNextAsync().AsTask();
            try
            {
                while (true)
                {
                    _sessionControl.HandoffToken.ThrowIfCancellationRequested();
                    if (_sessionControl.StopAfterCurrentQsoRequested &&
                        assistant.RemoteCallsign is null)
                    {
                        await ReportSoftStopRequestedIfNeededAsync()
                            .ConfigureAwait(false);
                        await ReportProgressAsync(
                                "soft_stop_completed",
                                cqCallsSent,
                                options,
                                null,
                                sessionTimeout.Token,
                                cqCycleNumber: cqCycleNumber,
                                totalTransmissions: audit.Count)
                            .ConfigureAwait(false);
                        preserveReceiveAfterExit = receiveMonitoringConfirmed;
                        return new QsoRobotAgentRunResult(
                            true,
                            "soft_stop_completed",
                            assistant.Phase,
                            audit.AsReadOnly());
                    }

                    DateTimeOffset now = timeProvider.GetUtcNow();
                    TimeSpan leaseDelay = leaseRenewAtUtc - now;
                    if (leaseDelay < TimeSpan.Zero)
                    {
                        leaseDelay = TimeSpan.Zero;
                    }

                    Task leaseTimer = Task.Delay(
                        leaseDelay,
                        timeProvider,
                        sessionTimeout.Token);
                    Task? cqTimer = null;
                    if (cqDeadlineUtc is DateTimeOffset deadlineUtc)
                    {
                        TimeSpan delay = deadlineUtc - now;
                        if (delay < TimeSpan.Zero)
                        {
                            delay = TimeSpan.Zero;
                        }

                        cqTimer = Task.Delay(delay, timeProvider, sessionTimeout.Token);
                    }
                    Task? phaseTimer = phaseDeadlineUtc is DateTimeOffset phaseDeadline
                        ? Task.Delay(
                            MaxZero(phaseDeadline - now),
                            timeProvider,
                            sessionTimeout.Token)
                        : null;
                    Task? cooldownTimer = cooldownDeadlineUtc is DateTimeOffset cooldownDeadline
                        ? Task.Delay(
                            MaxZero(cooldownDeadline - now),
                            timeProvider,
                            sessionTimeout.Token)
                        : null;
                    List<Task> waiters = [moveNext, leaseTimer, _sessionControl.HandoffRequestedTask];
                    if (cqTimer is not null)
                    {
                        waiters.Add(cqTimer);
                    }
                    if (phaseTimer is not null)
                    {
                        waiters.Add(phaseTimer);
                    }
                    if (cooldownTimer is not null)
                    {
                        waiters.Add(cooldownTimer);
                    }
                    if (!softStopObserved)
                    {
                        waiters.Add(_sessionControl.StopAfterCurrentQsoRequestedTask);
                    }

                    Task completed = await Task.WhenAny(waiters).ConfigureAwait(false);
                    _sessionControl.HandoffToken.ThrowIfCancellationRequested();
                    // При отмене сеанса WhenAny может первым вернуть отменённый таймер CQ.
                    sessionTimeout.Token.ThrowIfCancellationRequested();
                    if (!softStopObserved &&
                        completed == _sessionControl.StopAfterCurrentQsoRequestedTask)
                    {
                        await ReportSoftStopRequestedIfNeededAsync()
                            .ConfigureAwait(false);
                        if (assistant.RemoteCallsign is null)
                        {
                            preserveReceiveAfterExit = receiveMonitoringConfirmed;
                            return new QsoRobotAgentRunResult(
                                true,
                                "soft_stop_completed",
                                assistant.Phase,
                                audit.AsReadOnly());
                        }
                        continue;
                    }
                    if (completed == leaseTimer)
                    {
                        await RenewLeaseAsync().ConfigureAwait(false);
                        continue;
                    }

                    if (cooldownTimer is not null && completed == cooldownTimer)
                    {
                        cooldownDeadlineUtc = null;
                        cooldownReason = null;
                        cqDeadlineUtc = options.InitiateCq
                            ? timeProvider.GetUtcNow()
                                .AddSeconds(options.ListenBetweenCqCyclesSeconds)
                            : null;
                        await ReportProgressAsync(
                                options.InitiateCq
                                    ? "patrol_listening"
                                    : "listening",
                                cqCallsSent,
                                options,
                                cqDeadlineUtc,
                                sessionTimeout.Token,
                                cqCycleNumber: cqCycleNumber,
                                totalTransmissions: audit.Count)
                            .ConfigureAwait(false);
                        if (_sessionControl.StopAfterCurrentQsoRequested)
                        {
                            await ReportSoftStopRequestedIfNeededAsync()
                                .ConfigureAwait(false);
                            preserveReceiveAfterExit = receiveMonitoringConfirmed;
                            return new QsoRobotAgentRunResult(
                                true,
                                "soft_stop_completed",
                                assistant.Phase,
                                audit.AsReadOnly());
                        }
                        continue;
                    }

                    if (phaseTimer is not null && completed == phaseTimer)
                    {
                        QsoPhase timedOutPhase = assistant.Phase;
                        if (retrySuggestion is not null &&
                            phaseRetryCount < options.MaximumPhaseRetries)
                        {
                            if (reservedCallsign is not null)
                            {
                                try
                                {
                                    WorkedBeforeResponse renewed =
                                        await agent.CheckWorkedBeforeAsync(
                                                new CheckWorkedBeforeRequest(
                                                    reservedCallsign,
                                                    options.FrequencyHz,
                                                    options.WorkedBeforeWindowHours,
                                                    workedBeforeSessionId,
                                                    ReservationSeconds: Math.Min(
                                                        120,
                                                        options.SessionDurationSeconds),
                                                    ReservationAction:
                                                        WorkedReservationAction.Renew, Scope: options.RepeatScope),
                                                leaseToken,
                                                sessionTimeout.Token)
                                            .ConfigureAwait(false);
                                    if (!renewed.AutomaticReplyAllowed || !renewed.Reserved)
                                    {
                                        return new QsoRobotAgentRunResult(
                                            false,
                                            "reservation_lost",
                                            assistant.Phase,
                                            audit.AsReadOnly());
                                    }
                                }
                                catch (NotSupportedException)
                                {
                                    // Compatibility with an older Agent.
                                }
                            }

                            phaseRetryCount++;
                            await ReportProgressAsync(
                                    "phase_retry_transmitting",
                                    cqCallsSent,
                                    options,
                                    null,
                                    sessionTimeout.Token,
                                    retrySuggestion.Kind,
                                    retrySuggestion.Text,
                                    cqCycleNumber,
                                    audit.Count,
                                    HumanizedCwKeyingPlanner.DeriveSeed(
                                        options.TimingSeed,
                                        audit.Count + 1),
                                    assistant.RemoteCallsign,
                                    $"{timedOutPhase}|{phaseRetryCount}|" +
                                    $"{options.MaximumPhaseRetries}")
                                .ConfigureAwait(false);
                            var retried = await SendAsync(
                                    retrySuggestion,
                                    timeProvider.GetUtcNow(),
                                    confirmAssistant: false)
                                .ConfigureAwait(false);
                            if (!retried.Success)
                            {
                                return new QsoRobotAgentRunResult(
                                    false,
                                    retried.Failure!,
                                    assistant.Phase,
                                    audit.AsReadOnly());
                            }

                            int retryWaitSeconds = timedOutPhase == QsoPhase.AwaitingExchange
                                ? options.ExchangeTimeoutSeconds
                                : options.ClosingTimeoutSeconds;
                            phaseDeadlineUtc = timeProvider.GetUtcNow()
                                .AddSeconds(retryWaitSeconds);
                            await ReportProgressAsync(
                                    "phase_retry_waiting",
                                    cqCallsSent,
                                    options,
                                    phaseDeadlineUtc,
                                    sessionTimeout.Token,
                                    retrySuggestion.Kind,
                                    cqCycleNumber: cqCycleNumber,
                                    totalTransmissions: audit.Count,
                                    remoteCallsign: assistant.RemoteCallsign,
                                    detail: $"{timedOutPhase}|{phaseRetryCount}|" +
                                    $"{options.MaximumPhaseRetries}")
                                .ConfigureAwait(false);
                            continue;
                        }

                        if (reservedCallsign is not null)
                        {
                            try
                            {
                                await agent.CheckWorkedBeforeAsync(
                                        new CheckWorkedBeforeRequest(
                                            reservedCallsign,
                                            options.FrequencyHz,
                                            options.WorkedBeforeWindowHours,
                                            workedBeforeSessionId,
                                            ReservationAction:
                                                WorkedReservationAction.Release, Scope: options.RepeatScope),
                                        leaseToken,
                                        CancellationToken.None)
                                    .ConfigureAwait(false);
                            }
                            catch (NotSupportedException)
                            {
                                // Compatibility with an older Agent.
                            }
                            reservedCallsign = null;
                        }

                        assistant.Reset();
                        receiveBuffer = string.Empty;
                        retrySuggestion = null;
                        if (currentSpeed != options.WordsPerMinute) armMessagesRemaining = 0;
                        currentSpeed = options.WordsPerMinute;
                        phaseRetryCount = 0;
                        phaseDeadlineUtc = null;
                        cqDeadlineUtc = null;
                        cooldownReason = $"phase_retry_exhausted|{timedOutPhase}";
                        cooldownDeadlineUtc = timeProvider.GetUtcNow()
                            .AddSeconds(options.CooldownSeconds);
                        await ReportProgressAsync(
                                "cooldown",
                                cqCallsSent,
                                options,
                                cooldownDeadlineUtc,
                                sessionTimeout.Token,
                                cqCycleNumber: cqCycleNumber,
                                totalTransmissions: audit.Count,
                                detail: cooldownReason)
                            .ConfigureAwait(false);
                        continue;
                    }

                    if (cqTimer is not null && completed == cqTimer)
                    {
                        if (cqCallsSent >= options.MaximumCqCalls)
                        {
                            cqCallsSent = 0;
                            cqCycleNumber++;
                            cqDeadlineUtc = timeProvider.GetUtcNow()
                                .AddSeconds(options.ListenBetweenCqCyclesSeconds);
                            await ReportProgressAsync(
                                    "patrol_listening",
                                    cqCallsSent,
                                    options,
                                    cqDeadlineUtc,
                                    sessionTimeout.Token,
                                    cqCycleNumber: cqCycleNumber,
                                    totalTransmissions: audit.Count)
                                .ConfigureAwait(false);
                            continue;
                        }

                        if (audit.Count >= options.MaximumTotalTransmissions)
                        {
                            preserveReceiveAfterExit = receiveMonitoringConfirmed;
                            return new QsoRobotAgentRunResult(
                                false,
                                "transmission_limit_reached",
                                assistant.Phase,
                                audit.AsReadOnly());
                        }

                        QsoSuggestion cq = assistant.PrepareOutgoingCq();
                        await ReportProgressAsync(
                                "transmitting_cq",
                                cqCallsSent,
                                options,
                                null,
                                sessionTimeout.Token,
                                cq.Kind,
                                cq.Text,
                                cqCycleNumber,
                                audit.Count,
                                HumanizedCwKeyingPlanner.DeriveSeed(
                                    options.TimingSeed,
                                    audit.Count + 1))
                            .ConfigureAwait(false);
                        DateTimeOffset cqEvaluatedAtUtc = timeProvider.GetUtcNow();
                        var sentCq = await SendAsync(cq, cqEvaluatedAtUtc).ConfigureAwait(false);
                        if (!sentCq.Success)
                        {
                            preserveReceiveAfterExit =
                                sentCq.Failure == "attempt_limit" && receiveMonitoringConfirmed;
                            return new QsoRobotAgentRunResult(
                                false,
                                sentCq.Failure!,
                                assistant.Phase,
                                audit.AsReadOnly());
                        }

                        qsoStartedAtUtc = cqEvaluatedAtUtc;
                        QsoStartedAtUtc = qsoStartedAtUtc;
                        cqCallsSent++;
                        cqDeadlineUtc = timeProvider.GetUtcNow().AddSeconds(options.ReplyWaitSeconds);
                        await ReportProgressAsync(
                                "awaiting_reply",
                                cqCallsSent,
                                options,
                                cqDeadlineUtc,
                                sessionTimeout.Token,
                                cqCycleNumber: cqCycleNumber,
                                totalTransmissions: audit.Count)
                            .ConfigureAwait(false);
                        continue;
                    }

                    if (!await moveNext.ConfigureAwait(false))
                    {
                        return new QsoRobotAgentRunResult(
                            false,
                            "event_stream_ended",
                            assistant.Phase,
                            audit.AsReadOnly());
                    }

                    AgentEvent agentEvent = events.Current;
                    if (agentEvent.Sequence <= lastObservedEventSequence)
                    {
                        moveNext = events.MoveNextAsync().AsTask();
                        continue;
                    }
                    lastObservedEventSequence = agentEvent.Sequence;
                    string? terminalOutcome = agentEvent.Type switch
                    {
                        AgentEventType.StopRequested => "stop_requested",
                        AgentEventType.QsoRobotDisarmed => "robot_disarmed",
                        AgentEventType.Error => "agent_error",
                        _ => null
                    };
                    if (terminalOutcome is not null)
                    {
                        return new QsoRobotAgentRunResult(
                            false,
                            terminalOutcome,
                            assistant.Phase,
                            audit.AsReadOnly());
                    }

                    if (cooldownDeadlineUtc is not null)
                    {
                        moveNext = events.MoveNextAsync().AsTask();
                        continue;
                    }

                    if (cqDeadlineUtc.HasValue && CwReceiveGuard.IsBusy(agentEvent))
                    {
                        DateTimeOffset clear = timeProvider.GetUtcNow().AddSeconds(Math.Max(2, options.ListenBeforeTransmitSeconds));
                        if (clear > cqDeadlineUtc.Value) cqDeadlineUtc = clear;
                    }
                    if (!reception.Accept(agentEvent, acceptDecodedAfterUtc, agent is IAgentRobotEventClient,
                            assistant.RemoteCallsign is not null, ref receiveBuffer) || agentEvent.DecodedCw is null)
                    {
                        moveNext = events.MoveNextAsync().AsTask();
                        continue;
                    }

                    receiveBuffer = AppendFragment(receiveBuffer, agentEvent.DecodedCw.Text);
                    if (StandardQsoAssistant.HasTurnEnd(receiveBuffer) && !CqMessageParser.IsOpenCq(receiveBuffer))
                    {
                        receiveBuffer = string.Empty;
                        moveNext = events.MoveNextAsync().AsTask();
                        continue;
                    }
                    bool selectingCorrespondent = assistant.RemoteCallsign is null;
                    if (selectingCorrespondent && automationPolicy is not null && StandardQsoAssistant.HasTurnEnd(receiveBuffer))
                    {
                        string originalTurn = receiveBuffer;
                        string? selected = await automationPolicy.SelectReceivedTurnAsync(receiveBuffer, options.FrequencyHz, sessionTimeout.Token)
                            .ConfigureAwait(false);
                        if (selected is null)
                        {
                            receiveBuffer = string.Empty;
                            moveNext = events.MoveNextAsync().AsTask();
                            continue;
                        }
                        if (selected != originalTurn) reception = new(options.FrequencyHz);
                        receiveBuffer = selected;
                    }
                    bool withinPhase = assistant.RemoteCallsign is not null && phaseDeadlineUtc > timeProvider.GetUtcNow();
                    bool shortReply = withinPhase && reception.HasEstablishedTone &&
                        (agent is not IAgentRobotEventClient || CwReceiveGuard.IsRecent(agentEvent.TimestampUtc, acceptDecodedAfterUtc, CwReceiveGuard.ReplyAge));
                    CwOperatingRequest? request = withinPhase && retrySuggestion is not null &&
                        phaseRetryCount < options.MaximumPhaseRetries
                        ? CwOperatingRequest.Parse(receiveBuffer, profile, retrySuggestion, shortReply) : null;
                    QsoSuggestion? suggestion = request is not null
                        ? retrySuggestion! with { Text = request.Text }
                        : assistant.ProcessReceived(receiveBuffer, allowShortReply: shortReply);
                    if (suggestion is null)
                    {
                        if (StandardQsoAssistant.HasTurnEnd(receiveBuffer))
                        {
                            reception.InvalidateShortReplies();
                            receiveBuffer = string.Empty;
                        }
                        if (options.InitiateCq && assistant.RemoteCallsign is null)
                        {
                            if (cqCallsSent > 0)
                            {
                                cqCycleNumber++;
                            }

                            cqCallsSent = 0;
                            cqDeadlineUtc = timeProvider.GetUtcNow()
                                .AddSeconds(options.ListenBetweenCqCyclesSeconds);
                            await ReportProgressAsync(
                                    "activity_patrol_listening",
                                    cqCallsSent,
                                    options,
                                    cqDeadlineUtc,
                                    sessionTimeout.Token,
                                    cqCycleNumber: cqCycleNumber,
                                    totalTransmissions: audit.Count)
                                .ConfigureAwait(false);
                        }

                        moveNext = events.MoveNextAsync().AsTask();
                        continue;
                    }

                    if (selectingCorrespondent)
                    {
                        if (suggestion.Kind == QsoSuggestionKind.AnswerCq)
                        {
                            qsoStartedAtUtc = agentEvent.TimestampUtc;
                            QsoStartedAtUtc = qsoStartedAtUtc;
                        }
                        WorkedBeforeResponse decision;
                        try
                        {
                            decision = await agent.CheckWorkedBeforeAsync(
                                    new CheckWorkedBeforeRequest(
                                        suggestion.RemoteCallsign,
                                        options.FrequencyHz,
                                        options.WorkedBeforeWindowHours,
                                        workedBeforeSessionId,
                                        Reserve: false,
                                        ReservationSeconds: Math.Min(
                                            120,
                                            options.SessionDurationSeconds),
                                        ReservationAction:
                                            WorkedReservationAction.Acquire, Scope: options.RepeatScope),
                                    leaseToken,
                                    sessionTimeout.Token)
                                .ConfigureAwait(false);
                        }
                        catch (NotSupportedException)
                        {
                            WorkedBeforeMatch fallback = workedBefore.Evaluate(
                                suggestion.RemoteCallsign,
                                options.FrequencyHz);
                            decision = new WorkedBeforeResponse(
                                fallback.IsWorkedBefore
                                    ? WorkedBeforeDecision.WorkedThisBandWithinWindow
                                    : WorkedBeforeDecision.NeverWorked,
                                fallback.Callsign,
                                fallback.BandName,
                                !fallback.IsWorkedBefore,
                                fallback.LastWorkedAtUtc,
                                Reserved: !fallback.IsWorkedBefore);
                        }

                        if (!decision.AutomaticReplyAllowed)
                        {
                            cooldownDeadlineUtc = timeProvider.GetUtcNow()
                                .AddSeconds(options.CooldownSeconds);
                            await ReportProgressAsync(
                                    "worked_before_skipped",
                                    cqCallsSent,
                                    options,
                                    cooldownDeadlineUtc,
                                    sessionTimeout.Token,
                                    cqCycleNumber: cqCycleNumber,
                                    totalTransmissions: audit.Count,
                                    remoteCallsign: decision.NormalizedCallsign,
                                    detail: $"{decision.Decision}|{decision.BandName}")
                                .ConfigureAwait(false);
                            assistant = new StandardQsoAssistant(profile, requireTurnEnd: true);
                            Session = assistant;
                            receiveBuffer = string.Empty;
                            qsoStartedAtUtc = timeProvider.GetUtcNow();
                            QsoStartedAtUtc = qsoStartedAtUtc;
                            retrySuggestion = null;
                            if (currentSpeed != options.WordsPerMinute) armMessagesRemaining = 0;
                            currentSpeed = options.WordsPerMinute;
                            phaseRetryCount = 0;
                            phaseDeadlineUtc = null;
                            cqCallsSent = 0;
                            cqCycleNumber++;
                            cqDeadlineUtc = null;
                            cooldownReason =
                                $"worked_before_skipped|{decision.Decision}|{decision.BandName}";
                            await ReportProgressAsync(
                                    "cooldown",
                                    cqCallsSent,
                                    options,
                                    cooldownDeadlineUtc,
                                    sessionTimeout.Token,
                                    cqCycleNumber: cqCycleNumber,
                                    totalTransmissions: audit.Count,
                                    remoteCallsign: decision.NormalizedCallsign,
                                    detail: cooldownReason)
                                .ConfigureAwait(false);
                            if (_sessionControl.StopAfterCurrentQsoRequested)
                            {
                                await ReportSoftStopRequestedIfNeededAsync()
                                    .ConfigureAwait(false);
                                preserveReceiveAfterExit = receiveMonitoringConfirmed;
                                return new QsoRobotAgentRunResult(
                                    true,
                                    "soft_stop_completed",
                                    assistant.Phase,
                                    audit.AsReadOnly());
                            }

                            moveNext = events.MoveNextAsync().AsTask();
                            continue;
                        }

                        if (decision.Reserved)
                        {
                            reservedCallsign = decision.NormalizedCallsign;
                        }
                    }
                    else if (reservedCallsign is not null)
                    {
                        try
                        {
                            WorkedBeforeResponse renewed = await agent.CheckWorkedBeforeAsync(
                                    new CheckWorkedBeforeRequest(
                                        reservedCallsign,
                                        options.FrequencyHz,
                                        options.WorkedBeforeWindowHours,
                                        workedBeforeSessionId,
                                        ReservationSeconds: Math.Min(
                                            120,
                                            options.SessionDurationSeconds),
                                        ReservationAction:
                                            WorkedReservationAction.Renew, Scope: options.RepeatScope),
                                    leaseToken,
                                    sessionTimeout.Token)
                                .ConfigureAwait(false);
                            if (!renewed.AutomaticReplyAllowed || !renewed.Reserved)
                            {
                                preserveReceiveAfterExit = receiveMonitoringConfirmed;
                                return new QsoRobotAgentRunResult(
                                    false,
                                    "reservation_lost",
                                    assistant.Phase,
                                    audit.AsReadOnly());
                            }
                        }
                        catch (NotSupportedException)
                        {
                            // Compatibility with an older Agent.
                        }
                    }

                    receiveBuffer = string.Empty;
                    cqDeadlineUtc = null;
                    if (options.InitiateCq && assistant.RemoteCallsign is not null)
                    {
                        await ReportProgressAsync(
                                "correspondent_detected",
                                cqCallsSent,
                                options,
                                null,
                                sessionTimeout.Token,
                                cqCycleNumber: cqCycleNumber,
                                totalTransmissions: audit.Count)
                            .ConfigureAwait(false);
                    }
                    DateTimeOffset evaluatedAtUtc = timeProvider.GetUtcNow();
                    await ReportProgressAsync(
                            suggestion.Kind switch
                            {
                                QsoSuggestionKind.AnswerCq => "transmitting_answer",
                                QsoSuggestionKind.SendExchange => "transmitting_exchange",
                                QsoSuggestionKind.CloseQso => "transmitting_closing",
                                _ => "transmitting"
                            },
                            cqCallsSent,
                            options,
                            null,
                            sessionTimeout.Token,
                            suggestion.Kind,
                            suggestion.Text,
                            cqCycleNumber,
                            audit.Count,
                            HumanizedCwKeyingPlanner.DeriveSeed(
                                options.TimingSeed,
                                audit.Count + 1))
                        .ConfigureAwait(false);
                    if (request is not null)
                    {
                        int speed = Math.Clamp(currentSpeed + request.SpeedChange,
                            AgentProtocol.MinimumCwWordsPerMinute, options.WordsPerMinute);
                        if (speed != currentSpeed) armMessagesRemaining = 0;
                        currentSpeed = speed;
                    }
                    var sent = await SendAsync(suggestion, evaluatedAtUtc, confirmAssistant: request is null).ConfigureAwait(false);
                    if (!sent.Success)
                    {
                        preserveReceiveAfterExit =
                            sent.Failure == "attempt_limit" && receiveMonitoringConfirmed;
                        return new QsoRobotAgentRunResult(
                            false,
                            sent.Failure!,
                            assistant.Phase,
                            audit.AsReadOnly());
                    }

                    if (request is null)
                    {
                        retrySuggestion = assistant.Phase switch
                        {
                            QsoPhase.AwaitingExchange or QsoPhase.AwaitingClosing => suggestion,
                            _ => null
                        };
                        phaseRetryCount = 0;
                    }
                    else phaseRetryCount++;
                    phaseDeadlineUtc = assistant.Phase switch
                    {
                        QsoPhase.AwaitingExchange => timeProvider.GetUtcNow()
                            .AddSeconds(options.ExchangeTimeoutSeconds),
                        QsoPhase.AwaitingClosing => timeProvider.GetUtcNow()
                            .AddSeconds(options.ClosingTimeoutSeconds),
                        _ => null
                    };

                    if (assistant.Phase == QsoPhase.Completed)
                    {
                        phaseDeadlineUtc = null;
                        retrySuggestion = null;
                        await agent.AppendQsoLogAsync(
                                leaseToken,
                                new AppendQsoLogRequest(
                                    qsoStartedAtUtc,
                                    suggestion.RemoteCallsign,
                                    options.FrequencyHz,
                                    assistant.SentRst,
                                    assistant.ReceivedRst),
                                sessionTimeout.Token)
                            .ConfigureAwait(false);
                        if (reservedCallsign is not null)
                        {
                            try
                            {
                                await agent.CheckWorkedBeforeAsync(
                                        new CheckWorkedBeforeRequest(
                                            reservedCallsign,
                                            options.FrequencyHz,
                                            options.WorkedBeforeWindowHours,
                                            workedBeforeSessionId,
                                            ReservationAction:
                                                WorkedReservationAction.Commit, Scope: options.RepeatScope),
                                        leaseToken,
                                        sessionTimeout.Token)
                                    .ConfigureAwait(false);
                            }
                            catch (NotSupportedException)
                            {
                                // Compatibility with an older Agent.
                            }
                            reservedCallsign = null;
                        }
                        workedBefore.MarkWorked(
                            suggestion.RemoteCallsign,
                            options.FrequencyHz);
                        if (!options.ContinueAfterCompletedQso)
                        {
                            preserveReceiveAfterExit = receiveMonitoringConfirmed;
                            if (_sessionControl.StopAfterCurrentQsoRequested)
                            {
                                await ReportSoftStopRequestedIfNeededAsync()
                                    .ConfigureAwait(false);
                                preserveReceiveAfterExit = receiveMonitoringConfirmed;
                                return new QsoRobotAgentRunResult(
                                    true,
                                    "soft_stop_completed",
                                    assistant.Phase,
                                    audit.AsReadOnly());
                            }
                            return new QsoRobotAgentRunResult(
                                true,
                                "completed",
                                assistant.Phase,
                                audit.AsReadOnly());
                        }

                        assistant = new StandardQsoAssistant(profile, requireTurnEnd: true);
                        Session = assistant;
                        receiveBuffer = string.Empty;
                        if (currentSpeed != options.WordsPerMinute) armMessagesRemaining = 0;
                        currentSpeed = options.WordsPerMinute;
                        qsoStartedAtUtc = timeProvider.GetUtcNow();
                        QsoStartedAtUtc = qsoStartedAtUtc;
                        cqCallsSent = 0;
                        cqCycleNumber++;
                        cqDeadlineUtc = null;
                        cooldownReason = "qso_completed";
                        cooldownDeadlineUtc = qsoStartedAtUtc
                            .AddSeconds(options.CooldownSeconds);
                        await ReportProgressAsync(
                                "cooldown",
                                cqCallsSent,
                                options,
                                cooldownDeadlineUtc,
                                sessionTimeout.Token,
                                cqCycleNumber: cqCycleNumber,
                                totalTransmissions: audit.Count,
                                detail: cooldownReason)
                            .ConfigureAwait(false);
                        if (_sessionControl.StopAfterCurrentQsoRequested)
                        {
                            await ReportSoftStopRequestedIfNeededAsync()
                                .ConfigureAwait(false);
                            preserveReceiveAfterExit = receiveMonitoringConfirmed;
                            return new QsoRobotAgentRunResult(
                                true,
                                "soft_stop_completed",
                                QsoPhase.Completed,
                                audit.AsReadOnly());
                        }
                        moveNext = events.MoveNextAsync().AsTask();
                        continue;
                    }

                    if (phaseDeadlineUtc is not null)
                    {
                        await ReportProgressAsync(
                                assistant.Phase == QsoPhase.AwaitingExchange
                                    ? "awaiting_exchange"
                                    : "awaiting_closing",
                                cqCallsSent,
                                options,
                                phaseDeadlineUtc,
                                sessionTimeout.Token,
                                cqCycleNumber: cqCycleNumber,
                                totalTransmissions: audit.Count,
                                remoteCallsign: assistant.RemoteCallsign,
                                detail: $"0|{options.MaximumPhaseRetries}")
                            .ConfigureAwait(false);
                    }

                    moveNext = events.MoveNextAsync().AsTask();
                }
            }
            finally
            {
                eventStreamCancellation.Cancel();
                try
                {
                    await moveNext.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (eventStreamCancellation.IsCancellationRequested)
                {
                    // Expected background reader completion before enumerator disposal.
                }
            }
        }
        catch (OperationCanceledException) when (_sessionControl.HandoffRequested && !cancellationToken.IsCancellationRequested)
        {
            preserveReceiveAfterExit = receiveMonitoringConfirmed;
            return new(false, "mode_handoff", assistant?.Phase ?? QsoPhase.Listening, audit.AsReadOnly());
        }
        catch (OperationCanceledException) when (
            sessionTimeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            preserveReceiveAfterExit = receiveMonitoringConfirmed;
            return new QsoRobotAgentRunResult(
                false,
                "session_timeout",
                assistant?.Phase ?? QsoPhase.Listening,
                audit.AsReadOnly());
        }
        finally
        {
            if (leaseToken is not null && !(stopHandledByHost && cancellationToken.IsCancellationRequested))
            {
                try
                {
                    if (reservedCallsign is not null)
                    {
                        try
                        {
                            await agent.CheckWorkedBeforeAsync(
                                    new CheckWorkedBeforeRequest(
                                        reservedCallsign,
                                        options.FrequencyHz,
                                        options.WorkedBeforeWindowHours,
                                        workedBeforeSessionId,
                                        ReservationAction:
                                            WorkedReservationAction.Release, Scope: options.RepeatScope),
                                    leaseToken,
                                    CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch (Exception exception) when (
                            exception is HttpRequestException or NotSupportedException)
                        {
                            // The short Agent-side TTL remains the network-failure fallback.
                        }
                        reservedCallsign = null;
                    }

                    if (!preserveReceiveAfterExit &&
                        sessionTimeout.IsCancellationRequested &&
                        !cancellationToken.IsCancellationRequested)
                    {
                        try
                        {
                            AgentStatusResponse status = await agent
                                .GetStatusAsync(CancellationToken.None)
                                .ConfigureAwait(false);
                            preserveReceiveAfterExit = RobotReceiveContinuation.IsMonitoring(status);
                        }
                        catch (HttpRequestException)
                        {
                            // After a network failure, the last confirmed RX state is the
                            // only available basis for a safety decision.
                        }
                    }

                    if (preserveReceiveAfterExit)
                    {
                        AgentStatusResponse status = await agent.GetStatusAsync(CancellationToken.None).ConfigureAwait(false);
                        preserveReceiveAfterExit = !cancellationToken.IsCancellationRequested &&
                            RobotReceiveContinuation.IsMonitoring(status);
                    }
                    if (!preserveReceiveAfterExit)
                    {
                        await agent.StopAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                }
                finally
                {
                    if (!ownsLease && !(stopHandledByHost && cancellationToken.IsCancellationRequested))
                    {
                        try
                        {
                            await agent.DisarmQsoRobotAsync(leaseToken, CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch (HttpRequestException)
                        {
                            // STOP or lease loss has already removed the arm.
                        }
                    }
                    else
                    {
                        try
                        {
                            await agent.ReleaseLeaseAsync(leaseToken, CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch (HttpRequestException)
                        {
                            // STOP or lease expiry has already removed automatic TX permission.
                        }
                    }
                }
            }
        }
    }

    private const int OperatorLeaseManagerMaximumDurationSeconds = 300;

    private ValueTask ReportProgressAsync(
        string stage,
        int cqCallsSent,
        QsoRobotAgentRunOptions options,
        DateTimeOffset? deadlineUtc,
        CancellationToken cancellationToken,
        QsoSuggestionKind? suggestionKind = null,
        string? transmitText = null,
        int cqCycleNumber = 1,
        int totalTransmissions = 0,
        int timingSeed = 0,
        string? remoteCallsign = null,
        string? detail = null) =>
        progressSink?.ReportAsync(
            new QsoRobotAgentProgress(
                stage,
                cqCallsSent,
                options.MaximumCqCalls,
                deadlineUtc,
                suggestionKind,
                transmitText,
                cqCycleNumber,
                totalTransmissions,
                timingSeed,
                remoteCallsign,
                detail),
            cancellationToken) ?? ValueTask.CompletedTask;

    private static void ValidateOptions(QsoRobotAgentRunOptions options)
    {
        if (options.ExistingLeaseToken is not null &&
            string.IsNullOrWhiteSpace(options.ExistingLeaseToken))
        {
            throw new ArgumentException("Existing lease token cannot be empty.", nameof(options));
        }

        if (options.RfPowerLevel is < 0 or > AgentProtocol.MaximumRfPowerLevel ||
            options.WordsPerMinute is < AgentProtocol.MinimumCwWordsPerMinute or
                > AgentProtocol.MaximumCwWordsPerMinute ||
            options.SessionDurationSeconds is < 30 or
                > AgentProtocol.MaximumQsoRobotSessionDurationSeconds ||
            options.MaximumCqCalls is < 1 or > 3 ||
            options.ListenBeforeTransmitSeconds is < 0 or > 3_600 ||
            options.ReplyWaitSeconds is < 5 or > 120 ||
            options.ListenBetweenCqCyclesSeconds is < 5 or > 7_200 ||
            options.WorkedBeforeWindowHours is < 0 or
                > WorkedBeforePolicy.MaximumPersistedWindowHours ||
            options.ExchangeTimeoutSeconds is < 5 or > 300 ||
            options.ClosingTimeoutSeconds is < 5 or > 300 ||
            options.MaximumPhaseRetries is < 0 or > 5 ||
            options.CooldownSeconds is < 1 or > 300 ||
            options.MaximumTotalTransmissions is < 1 or
                > AgentProtocol.MaximumCqRobotTransmissionsPerSession)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
    }

    private static TimeSpan MaxZero(TimeSpan value) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : value;

    private static string AppendFragment(string buffer, string text)
    {
        string fragment = string.Join(
            ' ',
            text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string combined = string.IsNullOrEmpty(buffer) || StandardQsoAssistant.HasTurnEnd(buffer)
            ? fragment : $"{buffer} {fragment}";
        if (combined.Length <= MaximumReceiveBufferCharacters)
        {
            return combined;
        }

        int start = combined.Length - MaximumReceiveBufferCharacters;
        int nextSpace = combined.IndexOf(' ', start);
        return nextSpace >= 0
            ? combined[(nextSpace + 1)..]
            : combined[^MaximumReceiveBufferCharacters..];
    }
}
