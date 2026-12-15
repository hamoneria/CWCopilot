using CWCopilot.Agent.Client;
using CWCopilot.AI;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.Runtime.Ai;

public sealed class AiRobotAgentRunner(
    IAgentApiClient agent,
    IAiConversationProvider provider,
    AiOperatorDisclosure disclosure,
    TimeProvider timeProvider,
    IAiRobotAgentAuditSink? auditSink = null,
    IAiRobotAgentProgressSink? progressSink = null,
    RobotSessionControl? sessionControl = null,
    IRobotAutomationPolicy? automationPolicy = null,
    bool stopHandledByHost = false,
    bool requireContinuousReceive = false)
{
    private const int MaximumReceiveBufferCharacters = 600;
    private const int OperatorLeaseMaximumDurationSeconds = 300;
    private static readonly TimeSpan ReceiveGuardAfterTransmit = TimeSpan.FromMilliseconds(750);
    private readonly RobotSessionControl _sessionControl =
        sessionControl ?? new RobotSessionControl();

    public async Task<AiRobotAgentRunResult> RunAsync(
        AiRobotAgentRunOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
        DateTimeOffset startedAtUtc = timeProvider.GetUtcNow();
        string workedBeforeSessionId = $"ai-robot-{Guid.NewGuid():N}";
        using CancellationTokenSource sessionTimeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sessionTimeout.CancelAfter(TimeSpan.FromSeconds(options.SessionDurationSeconds));
        string? leaseToken = options.ExistingLeaseToken;
        bool ownsLease = leaseToken is null;
        List<AiRobotAgentAuditEvent> audit = [];
        string receiveBuffer = string.Empty;
        CwReceiveGuard reception = new(options.FrequencyHz);
        DateTimeOffset acceptDecodedAfterUtc = DateTimeOffset.MinValue;
        long lastObservedEventSequence = 0;
        int messagesSent = 0;
        int totalTransmissions = 0;
        string? reservedCallsign = null;
        DateTimeOffset qsoStartedAtUtc = startedAtUtc;
        FormalQsoLifecycle? formalQso = null;
        DateTimeOffset? closingGuardDeadlineUtc = null;
        int closingRepeatsSent = 0;
        bool preserveReceiveAfterExit = false;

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
            string? remoteCallsign = string.IsNullOrWhiteSpace(options.RemoteCallsign)
                ? null
                : options.RemoteCallsign.Trim().ToUpperInvariant();
            AiRobotSession? session = remoteCallsign is null
                ? null
                : CreateSession(profile, remoteCallsign, options.MaximumHistoryTurns);
            if (remoteCallsign is not null)
            {
                formalQso = new FormalQsoLifecycle(profile.Callsign, remoteCallsign);
                if (options.InitialHistory is { } history)
                {
                    session!.ImportHistory(history);
                    string received = " ";
                    foreach (AiConversationTurn turn in history)
                    {
                        if (turn.Role == AiConversationRole.RemoteOperator) received = turn.Text;
                        else if (!string.IsNullOrWhiteSpace(received))
                            formalQso.ObserveConfirmedExchange(received, turn.Text);
                    }
                }
            }
            bool workedBeforeChecked = false;
            if (ownsLease)
            {
                OperatorLeaseResponse lease = await agent.AcquireLeaseAsync(
                        new AcquireOperatorLeaseRequest(
                            "CWCopilot AI-robot",
                            OperatorLeaseMaximumDurationSeconds),
                        sessionTimeout.Token)
                    .ConfigureAwait(false);
                leaseToken = lease.LeaseToken;
            }
            else
            {
                await agent.RenewLeaseAsync(
                        leaseToken!,
                        new RenewOperatorLeaseRequest(OperatorLeaseMaximumDurationSeconds),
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
                throw new InvalidOperationException("AI robot USB audio receive is not running.");
            }
            // Use the Agent's clock as the receive freshness baseline. Remote
            // Desktop and Agent wall clocks are not required to be synchronized.
            acceptDecodedAfterUtc = monitoring.TimestampUtc;

            QsoRobotArmStatus capability = await agent.GetQsoRobotArmStatusAsync(
                    sessionTimeout.Token)
                .ConfigureAwait(false);
            if (!capability.CapabilityEnabled)
            {
                throw new InvalidOperationException("The Agent does not allow AI robot automatic TX.");
            }

            using CancellationTokenSource eventStreamCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(sessionTimeout.Token);
            await using IAsyncEnumerator<AgentEvent> events = WatchWithContinuationAsync(
                    options, acceptDecodedAfterUtc, eventStreamCancellation.Token)
                .GetAsyncEnumerator(eventStreamCancellation.Token);
            Task<bool> moveNext = events.MoveNextAsync().AsTask();

            await ReportProgressAsync(
                    new AiRobotAgentProgress(
                        "listening",
                        remoteCallsign,
                        null,
                        messagesSent,
                        remoteCallsign is null
                            ? "Listening; the first decoded CQ or addressed call will be selected."
                            : $"Listening for {remoteCallsign}."),
                    sessionTimeout.Token)
                .ConfigureAwait(false);

            QsoRobotSafetyPolicy policy = new(
                new QsoRobotSafetyOptions
                {
                    OperatorEnabled = true,
                    AgentAutomaticTransmitCapabilityEnabled = true,
                    MaximumRfPowerLevel = options.RfPowerLevel,
                    MaximumAttemptsPerQso = options.InitiateCq
                        ? AgentProtocol.MaximumCqRobotTransmissionsPerSession
                        : options.MaximumMessages,
                    MaximumSessionDuration = TimeSpan.FromSeconds(options.SessionDurationSeconds)
                });

            async Task<(bool Success, string Outcome)> SendCqAsync(
                int cqCallsSent,
                int cqCycleNumber)
            {
                string text = $"CQ CQ DE {profile.Callsign} {profile.Callsign} K";
                int timingSeed = HumanizedCwKeyingPlanner.DeriveSeed(
                    options.TimingSeed,
                    totalTransmissions + 1);
                MorseKeyingPlan plan = HumanizedCwKeyingPlanner.Create(
                    text,
                    options.WordsPerMinute,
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
                        timeProvider.GetUtcNow(),
                        options.FrequencyHz,
                        options.RfPowerLevel,
                        plan.Text.Length,
                        plan.TotalDuration,
                        totalTransmissions,
                        timeProvider.GetUtcNow() - startedAtUtc,
                        OperatorProfileConfigured: true,
                        RadioReady: radioReady,
                        ReceivePipelineHealthy: receivePipelineHealthy,
                        StopRequested: false));
                bool accepted = false;
                bool restored = false;
                string agentDecision = decision.Code;
                await ReportProgressAsync(
                        new AiRobotAgentProgress(
                            "transmitting_cq",
                            null,
                            plan.Text,
                            messagesSent,
                            $"Transmitting CQ {cqCallsSent + 1}/{options.MaximumCqCalls}, " +
                            $"series {cqCycleNumber}.",
                            timingSeed,
                            CqCallsSent: cqCallsSent,
                            MaximumCqCalls: options.MaximumCqCalls,
                            CqCycleNumber: cqCycleNumber),
                        sessionTimeout.Token)
                    .ConfigureAwait(false);
                if (decision.Allowed)
                {
                    await agent.RenewLeaseAsync(
                            leaseToken,
                            new RenewOperatorLeaseRequest(OperatorLeaseMaximumDurationSeconds),
                            sessionTimeout.Token)
                        .ConfigureAwait(false);
                    QsoRobotArmStatus arm = await agent.ArmQsoRobotAsync(
                            leaseToken,
                            new QsoRobotArmRequest(
                                AgentProtocol.QsoRobotArmConfirmation,
                                options.FrequencyHz,
                                options.RfPowerLevel,
                                options.WordsPerMinute,
                                DurationSeconds: 90,
                                MaximumMessages: 1),
                            sessionTimeout.Token)
                        .ConfigureAwait(false);
                    if (!arm.CapabilityEnabled || !arm.IsArmed)
                    {
                        throw new InvalidOperationException(
                            "The Agent did not confirm the one-shot AI robot CQ arm.");
                    }

                    _sessionControl.HandoffToken.ThrowIfCancellationRequested();
                    sessionTimeout.Token.ThrowIfCancellationRequested();
                    SendCwResponse sent = await agent.SendQsoRobotCwAsync(
                            leaseToken,
                            new SendCwRequest(
                                plan.Text,
                                options.WordsPerMinute,
                                options.FrequencyHz,
                                options.RfPowerLevel,
                                AgentProtocol.QsoRobotCwConfirmation,
                                options.HumanizedTiming,
                                timingSeed),
                            sessionTimeout.Token)
                        .ConfigureAwait(false);
                    accepted = sent.Accepted;
                    restored = sent.RadioStateRestored;
                    if (accepted && restored)
                    {
                        totalTransmissions++;
                        acceptDecodedAfterUtc = sent.CompletedAtUtc + ReceiveGuardAfterTransmit;
                        if (!await RobotReceiveContinuation.ConfirmAsync(agent, leaseToken, sessionTimeout.Token)
                            .ConfigureAwait(false))
                        {
                            agentDecision = "audio_resume_failed";
                        }
                    }
                    else
                    {
                        agentDecision = accepted
                            ? "radio_restore_not_confirmed"
                            : "transmission_cancelled";
                    }
                }

                AiRobotAgentAuditEvent auditEvent = new(
                    audit.Count + 1,
                    "local-cq",
                    false,
                    false,
                    0,
                    text.Length,
                    0,
                    0,
                    "local_cq",
                    text.Length,
                    plan.TotalDuration.TotalSeconds,
                    agentDecision,
                    accepted,
                    restored,
                    options.FrequencyHz);
                audit.Add(auditEvent);
                if (auditSink is not null)
                {
                    await auditSink.AppendEventAsync(auditEvent, CancellationToken.None)
                        .ConfigureAwait(false);
                }

                return (accepted && restored && agentDecision == "allowed", agentDecision);
            }

            int cqCallsSent = 0;
            int cqCycleNumber = 1;
            DateTimeOffset? cqDeadlineUtc = options.InitiateCq
                ? timeProvider.GetUtcNow().AddSeconds(options.ListenBeforeTransmitSeconds)
                : null;
            bool softStopObserved = false;
            if (cqDeadlineUtc.HasValue)
            {
                await ReportProgressAsync(
                        new AiRobotAgentProgress(
                            "quiet_guard",
                            null,
                            null,
                            messagesSent,
                            "Listening before the first CQ series.",
                            DeadlineUtc: cqDeadlineUtc,
                            CqCallsSent: 0,
                            MaximumCqCalls: options.MaximumCqCalls,
                            CqCycleNumber: cqCycleNumber),
                        sessionTimeout.Token)
                    .ConfigureAwait(false);
            }

            try
            {
                while (true)
                {
                    _sessionControl.HandoffToken.ThrowIfCancellationRequested();
                    Task? cqTimer = null;
                    if (cqDeadlineUtc is DateTimeOffset deadline)
                    {
                        TimeSpan delay = deadline - timeProvider.GetUtcNow();
                        cqTimer = Task.Delay(
                            delay < TimeSpan.Zero ? TimeSpan.Zero : delay,
                            timeProvider,
                            sessionTimeout.Token);
                    }

                    List<Task> waiters = [moveNext, _sessionControl.HandoffRequestedTask];
                    Task? closingGuardTimer = closingGuardDeadlineUtc is DateTimeOffset
                        closingDeadline
                        ? Task.Delay(
                            MaxZero(closingDeadline - timeProvider.GetUtcNow()),
                            timeProvider,
                            sessionTimeout.Token)
                        : null;
                    if (cqTimer is not null)
                    {
                        waiters.Add(cqTimer);
                    }
                    if (closingGuardTimer is not null)
                    {
                        waiters.Add(closingGuardTimer);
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
                        softStopObserved = true;
                        await ReportProgressAsync(
                                new AiRobotAgentProgress(
                                    "soft_stop_requested",
                                    remoteCallsign,
                                    null,
                                    messagesSent,
                                    "stop_after_current_qso"),
                                sessionTimeout.Token)
                            .ConfigureAwait(false);
                        if (session is null)
                        {
                            preserveReceiveAfterExit = true;
                            return new AiRobotAgentRunResult(
                                true,
                                "soft_stop_completed",
                                messagesSent,
                                audit.AsReadOnly());
                        }
                        continue;
                    }
                    if (closingGuardTimer is not null && completed == closingGuardTimer)
                    {
                        preserveReceiveAfterExit = true;
                        return new AiRobotAgentRunResult(
                            true,
                            _sessionControl.StopAfterCurrentQsoRequested
                                ? "soft_stop_completed"
                                : "formal_qso_completed",
                            messagesSent,
                            audit.AsReadOnly());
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
                                    new AiRobotAgentProgress(
                                        "patrol_listening",
                                        null,
                                        null,
                                        messagesSent,
                                        "CQ series completed; listening until the next series.",
                                        DeadlineUtc: cqDeadlineUtc,
                                        CqCallsSent: 0,
                                        MaximumCqCalls: options.MaximumCqCalls,
                                        CqCycleNumber: cqCycleNumber),
                                    sessionTimeout.Token)
                                .ConfigureAwait(false);
                            continue;
                        }

                        if (totalTransmissions >=
                            AgentProtocol.MaximumCqRobotTransmissionsPerSession)
                        {
                            preserveReceiveAfterExit = true;
                            return new AiRobotAgentRunResult(
                                false,
                                "transmission_limit_reached",
                                messagesSent,
                                audit.AsReadOnly());
                        }

                        var sentCq = await SendCqAsync(cqCallsSent, cqCycleNumber)
                            .ConfigureAwait(false);
                        if (!sentCq.Success)
                        {
                            return new AiRobotAgentRunResult(
                                false,
                                sentCq.Outcome,
                                messagesSent,
                                audit.AsReadOnly());
                        }

                        cqCallsSent++;
                        cqDeadlineUtc = timeProvider.GetUtcNow()
                            .AddSeconds(options.ReplyWaitSeconds);
                        await ReportProgressAsync(
                                new AiRobotAgentProgress(
                                    "awaiting_cq_reply",
                                    null,
                                    null,
                                    messagesSent,
                                    $"CQ transmitted; waiting {options.ReplyWaitSeconds} seconds for a reply.",
                                    DeadlineUtc: cqDeadlineUtc,
                                    CqCallsSent: cqCallsSent,
                                    MaximumCqCalls: options.MaximumCqCalls,
                                    CqCycleNumber: cqCycleNumber),
                                sessionTimeout.Token)
                            .ConfigureAwait(false);
                        continue;
                    }

                    if (!await moveNext.ConfigureAwait(false))
                    {
                        if (closingGuardDeadlineUtc is not null)
                        {
                            preserveReceiveAfterExit = true;
                            return new AiRobotAgentRunResult(
                                true,
                                _sessionControl.StopAfterCurrentQsoRequested
                                    ? "soft_stop_completed"
                                    : "formal_qso_completed",
                                messagesSent,
                                audit.AsReadOnly());
                        }

                        return new AiRobotAgentRunResult(
                            false,
                            "event_stream_ended",
                            messagesSent,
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
                        AgentEventType.Error => "agent_error",
                        _ => null
                    };
                    if (terminalOutcome is not null)
                    {
                        return new AiRobotAgentRunResult(
                            false,
                            terminalOutcome,
                            messagesSent,
                            audit.AsReadOnly());
                    }

                    if (cqDeadlineUtc.HasValue && CwReceiveGuard.IsBusy(agentEvent))
                    {
                        DateTimeOffset clear = timeProvider.GetUtcNow().AddSeconds(Math.Max(2, options.ListenBeforeTransmitSeconds));
                        if (clear > cqDeadlineUtc.Value) cqDeadlineUtc = clear;
                    }
                    if (!reception.Accept(agentEvent, acceptDecodedAfterUtc, agent is IAgentRobotEventClient,
                            remoteCallsign is not null, ref receiveBuffer) || agentEvent.DecodedCw is null)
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
                    if (!StandardQsoAssistant.HasTurnEnd(receiveBuffer))
                    {
                        moveNext = events.MoveNextAsync().AsTask();
                        continue;
                    }
                    if (closingGuardDeadlineUtc is not null &&
                        (closingRepeatsSent >= 1 ||
                         remoteCallsign is null ||
                         !IsAddressedClosing(
                             receiveBuffer,
                             profile.Callsign,
                             remoteCallsign)))
                    {
                        receiveBuffer = string.Empty;
                        moveNext = events.MoveNextAsync().AsTask();
                        continue;
                    }
                    if (session is null)
                    {
                        if (automationPolicy is not null)
                        {
                            string? selected = await automationPolicy.SelectReceivedTurnAsync(receiveBuffer, options.FrequencyHz, sessionTimeout.Token)
                                .ConfigureAwait(false);
                            if (selected is null)
                            {
                                receiveBuffer = string.Empty;
                                moveNext = events.MoveNextAsync().AsTask();
                                continue;
                            }
                            receiveBuffer = selected;
                        }
                        if (!TryResolveRemoteCallsign(
                                receiveBuffer,
                                profile.Callsign,
                                out remoteCallsign))
                        {
                            receiveBuffer = string.Empty;
                            if (options.InitiateCq)
                            {
                                cqCallsSent = 0;
                                cqCycleNumber++;
                                cqDeadlineUtc = timeProvider.GetUtcNow()
                                    .AddSeconds(options.ListenBetweenCqCyclesSeconds);
                            }
                            moveNext = events.MoveNextAsync().AsTask();
                            continue;
                        }

                        cqDeadlineUtc = null;
                        session = CreateSession(profile, remoteCallsign!, options.MaximumHistoryTurns);
                        formalQso = new FormalQsoLifecycle(
                            profile.Callsign,
                            remoteCallsign!);
                        qsoStartedAtUtc = agentEvent.TimestampUtc;
                        await ReportProgressAsync(
                                new AiRobotAgentProgress(
                                    "correspondent_selected",
                                    remoteCallsign,
                                    null,
                                    messagesSent,
                                    $"Selected correspondent {remoteCallsign}."),
                                sessionTimeout.Token)
                            .ConfigureAwait(false);
                    }

                    if (remoteCallsign is not null && automationPolicy?.AllowsCorrespondent(remoteCallsign) == false)
                        return new(false, "correspondent_excluded", messagesSent, audit.AsReadOnly());
                    if (!workedBeforeChecked)
                    {
                        WorkedBeforeResponse decision;
                        try
                        {
                            decision = await agent.CheckWorkedBeforeAsync(
                                    new CheckWorkedBeforeRequest(
                                        remoteCallsign!,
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
                                remoteCallsign!,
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
                            await ReportProgressAsync(
                                    new AiRobotAgentProgress(
                                        "worked_before_skipped",
                                        decision.NormalizedCallsign,
                                        null,
                                        messagesSent,
                                        $"{decision.Decision}|{decision.BandName}"),
                                    sessionTimeout.Token)
                                .ConfigureAwait(false);
                            receiveBuffer = string.Empty;
                            remoteCallsign = null;
                            session = null;
                            formalQso = null;
                            if (options.InitiateCq)
                            {
                                cqCallsSent = 0;
                                cqCycleNumber++;
                                cqDeadlineUtc = timeProvider.GetUtcNow()
                                    .AddSeconds(options.ListenBetweenCqCyclesSeconds);
                            }

                            moveNext = events.MoveNextAsync().AsTask();
                            continue;
                        }

                        workedBeforeChecked = true;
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
                                return new AiRobotAgentRunResult(
                                    false,
                                    "reservation_lost",
                                    messagesSent,
                                    audit.AsReadOnly());
                            }
                        }
                        catch (NotSupportedException)
                        {
                            // Compatibility with an older Agent.
                        }
                    }

                    await ReportProgressAsync(
                            new AiRobotAgentProgress(
                                "ai_request",
                                remoteCallsign,
                                null,
                                messagesSent,
                                "Preparing a reply through the selected AI provider."),
                            sessionTimeout.Token)
                        .ConfigureAwait(false);
                    using CancellationTokenSource generationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                        sessionTimeout.Token, _sessionControl.HandoffToken);
                    AiRobotStepResult prepared = await session.PrepareReceivedAsync(
                            receiveBuffer,
                            options.WordsPerMinute,
                            generationCancellation.Token)
                        .ConfigureAwait(false);
                    if (!prepared.Audit.ProviderCalled &&
                        prepared.Decision.Code == "not_addressed_to_session")
                    {
                        receiveBuffer = string.Empty;
                        moveNext = events.MoveNextAsync().AsTask();
                        continue;
                    }

                    if (!prepared.Decision.Allowed)
                    {
                        await ReportProgressAsync(
                                new AiRobotAgentProgress(
                                    "ai_reply_rejected",
                                    remoteCallsign,
                                    null,
                                    messagesSent,
                                    prepared.Decision.Code),
                                sessionTimeout.Token)
                            .ConfigureAwait(false);
                    }

                    string receivedForHistory = receiveBuffer;
                    receiveBuffer = string.Empty;
                    string agentDecision = "not_requested";
                    bool agentAccepted = false;
                    bool radioStateRestored = false;
                    bool formalQsoCompletedThisStep = false;
                    if (prepared.Decision.Allowed && prepared.Decision.Message is not null)
                    {
                        int timingSeed = HumanizedCwKeyingPlanner.DeriveSeed(
                            options.TimingSeed,
                            messagesSent + 1);
                        MorseKeyingPlan plan = HumanizedCwKeyingPlanner.Create(
                            prepared.Decision.Message,
                            options.WordsPerMinute,
                            options.HumanizedTiming,
                            timingSeed);
                        if (automationPolicy is not null)
                            await automationPolicy.BeforeTransmitAsync(plan.TotalDuration, sessionTimeout.Token).ConfigureAwait(false);
                        AgentStatusResponse readyStatus = await agent.GetStatusAsync(sessionTimeout.Token)
                            .ConfigureAwait(false);
                        if (agent is IAgentRobotEventClient && readyStatus.TimestampUtc - agentEvent.TimestampUtc > CwReceiveGuard.ReplyAge)
                            return new(false, "stale_reply", messagesSent, audit.AsReadOnly());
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
                        QsoRobotPolicyDecision policyDecision = policy.Evaluate(
                            new QsoRobotTransmitContext(
                                timeProvider.GetUtcNow(),
                                options.FrequencyHz,
                                options.RfPowerLevel,
                                plan.Text.Length,
                                plan.TotalDuration,
                                totalTransmissions,
                                timeProvider.GetUtcNow() - startedAtUtc,
                                OperatorProfileConfigured: true,
                                RadioReady: radioReady,
                                ReceivePipelineHealthy: receivePipelineHealthy,
                                StopRequested: false));
                        agentDecision = policyDecision.Code;
                        if (policyDecision.Allowed)
                        {
                            await agent.RenewLeaseAsync(
                                    leaseToken,
                                    new RenewOperatorLeaseRequest(
                                        OperatorLeaseMaximumDurationSeconds),
                                    sessionTimeout.Token)
                                .ConfigureAwait(false);
                            QsoRobotArmStatus arm = await agent.ArmQsoRobotAsync(
                                    leaseToken,
                                    new QsoRobotArmRequest(
                                        AgentProtocol.QsoRobotArmConfirmation,
                                        options.FrequencyHz,
                                        options.RfPowerLevel,
                                        options.WordsPerMinute,
                                        DurationSeconds: 90,
                                        MaximumMessages: 1),
                                    sessionTimeout.Token)
                                .ConfigureAwait(false);
                            if (!arm.CapabilityEnabled || !arm.IsArmed)
                            {
                                throw new InvalidOperationException(
                                    "The Agent did not confirm the one-shot AI reply arm.");
                            }

                            await ReportProgressAsync(
                                    new AiRobotAgentProgress(
                                        "transmitting",
                                        remoteCallsign,
                                        plan.Text,
                                        messagesSent,
                                        "The Agent is transmitting an authorized AI reply.",
                                        timingSeed),
                                    sessionTimeout.Token)
                                .ConfigureAwait(false);
                            _sessionControl.HandoffToken.ThrowIfCancellationRequested();
                            sessionTimeout.Token.ThrowIfCancellationRequested();
                            SendCwResponse sent = await agent.SendQsoRobotCwAsync(
                                    leaseToken,
                                    new SendCwRequest(
                                        plan.Text,
                                        options.WordsPerMinute,
                                        options.FrequencyHz,
                                        options.RfPowerLevel,
                                        AgentProtocol.QsoRobotCwConfirmation,
                                        options.HumanizedTiming,
                                        timingSeed),
                                    sessionTimeout.Token)
                                .ConfigureAwait(false);
                            agentAccepted = sent.Accepted;
                            radioStateRestored = sent.RadioStateRestored;
                            if (agentAccepted && radioStateRestored)
                            {
                                session.ConfirmSent(receivedForHistory, prepared);
                                messagesSent++;
                                totalTransmissions++;
                                acceptDecodedAfterUtc = sent.CompletedAtUtc + ReceiveGuardAfterTransmit;
                                FormalQsoCompletion? formalCompletion =
                                    formalQso?.ObserveConfirmedExchange(
                                        receivedForHistory,
                                        plan.Text);
                                if (closingGuardDeadlineUtc is not null)
                                {
                                    closingRepeatsSent++;
                                }
                                if (formalCompletion is not null)
                                {
                                    await agent.AppendQsoLogAsync(
                                            leaseToken,
                                            new AppendQsoLogRequest(
                                                qsoStartedAtUtc,
                                                remoteCallsign!,
                                                options.FrequencyHz,
                                                formalCompletion.RstSent,
                                                formalCompletion.RstReceived),
                                            sessionTimeout.Token)
                                        .ConfigureAwait(false);
                                    workedBefore.MarkWorked(
                                        remoteCallsign!,
                                        options.FrequencyHz);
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
                                    formalQsoCompletedThisStep = true;
                                }
                                if (!await RobotReceiveContinuation.ConfirmAsync(agent, leaseToken, sessionTimeout.Token)
                                    .ConfigureAwait(false))
                                {
                                    agentDecision = "audio_resume_failed";
                                }
                                else if (messagesSent < options.MaximumMessages)
                                {
                                    await ReportProgressAsync(
                                            new AiRobotAgentProgress(
                                                "listening",
                                                remoteCallsign,
                                                null,
                                                messagesSent,
                                                $"Reply sent; listening for {remoteCallsign} again."),
                                            sessionTimeout.Token)
                                        .ConfigureAwait(false);
                                }
                            }
                            else if (!agentAccepted && radioStateRestored)
                            {
                                agentDecision = "transmission_cancelled";
                            }
                            else
                            {
                                agentDecision = "radio_restore_not_confirmed";
                            }
                        }
                    }

                    AiRobotAgentAuditEvent auditEvent = new(
                        prepared.Audit.Sequence,
                        prepared.Audit.ProviderId,
                        prepared.Audit.ProviderUsesNetwork,
                        prepared.Audit.ProviderCalled,
                        prepared.Audit.ReceivedCharacters,
                        prepared.Audit.ReplyCharacters,
                        prepared.Audit.HistoryTurns,
                        prepared.Audit.SharedFacts,
                        prepared.Audit.DecisionCode,
                        prepared.Audit.MessageCharacters,
                        prepared.Audit.EstimatedDuration.TotalSeconds,
                        agentDecision,
                        agentAccepted,
                        radioStateRestored,
                        options.FrequencyHz);
                    audit.Add(auditEvent);
                    if (auditSink is not null)
                    {
                        await auditSink.AppendEventAsync(auditEvent, CancellationToken.None)
                            .ConfigureAwait(false);
                    }

                    if (agentDecision is "transmission_cancelled" or
                        "radio_restore_not_confirmed" or "audio_resume_failed")
                    {
                        return new AiRobotAgentRunResult(
                            false,
                            agentDecision,
                            messagesSent,
                            audit.AsReadOnly());
                    }

                    if (prepared.Decision.Code is "ai_request_limit_reached" or "authentication_failed" or "endpoint_not_found" or
                        "rate_limited" or "provider_timeout" or "request_timeout" or "network_failure" or "provider_unavailable" or
                        "provider_rejected_request" or "provider_failure" or "invalid_response" or "response_too_large" or
                        "request_too_large" or "redirect_blocked" or "request_uri_unsafe")
                    {
                        preserveReceiveAfterExit = true;
                        return new(false, prepared.Decision.Code, messagesSent, audit.AsReadOnly());
                    }

                    if (prepared.Decision.Allowed && agentDecision != "allowed")
                    {
                        return new AiRobotAgentRunResult(
                            false,
                            agentDecision,
                            messagesSent,
                            audit.AsReadOnly());
                    }

                    if (formalQsoCompletedThisStep)
                    {
                        closingGuardDeadlineUtc = timeProvider.GetUtcNow()
                            .AddSeconds(options.CooldownSeconds);
                        await ReportProgressAsync(
                                new AiRobotAgentProgress(
                                    "closing_guard",
                                    remoteCallsign,
                                    null,
                                    messagesSent,
                                    "formal_qso_completed",
                                    DeadlineUtc: closingGuardDeadlineUtc),
                                sessionTimeout.Token)
                            .ConfigureAwait(false);
                        moveNext = events.MoveNextAsync().AsTask();
                        continue;
                    }

                    if (messagesSent >= options.MaximumMessages)
                    {
                        preserveReceiveAfterExit = true;
                        return new AiRobotAgentRunResult(
                            true,
                            closingGuardDeadlineUtc is not null
                                ? "formal_qso_completed"
                                : _sessionControl.StopAfterCurrentQsoRequested
                                ? "soft_stop_completed"
                                : "message_limit_reached",
                            messagesSent,
                            audit.AsReadOnly());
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
                catch (OperationCanceledException) when (
                    eventStreamCancellation.IsCancellationRequested)
                {
                    // Expected background reader completion before enumerator disposal.
                }
            }

        }
        catch (OperationCanceledException) when (_sessionControl.HandoffRequested && !cancellationToken.IsCancellationRequested)
        {
            preserveReceiveAfterExit = true;
            return new(false, "mode_handoff", messagesSent, audit.AsReadOnly());
        }
        catch (OperationCanceledException) when (
            sessionTimeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            preserveReceiveAfterExit = true;
            return new AiRobotAgentRunResult(
                true,
                "session_timeout",
                messagesSent,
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
                    if (preserveReceiveAfterExit)
                    {
                        AgentStatusResponse status = await agent.GetStatusAsync(CancellationToken.None).ConfigureAwait(false);
                        preserveReceiveAfterExit = !cancellationToken.IsCancellationRequested &&
                            RobotReceiveContinuation.IsMonitoring(status);
                    }
                    if (!preserveReceiveAfterExit)
                        await agent.StopAsync(CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    if (!ownsLease && !(stopHandledByHost && cancellationToken.IsCancellationRequested))
                        await agent.DisarmQsoRobotAsync(leaseToken, CancellationToken.None).ConfigureAwait(false);
                    if (ownsLease)
                    {
                        try
                        {
                            await agent.ReleaseLeaseAsync(leaseToken, CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch (HttpRequestException)
                        {
                            // STOP has already disarmed and disconnected the radio safely.
                        }
                    }
                }
            }
        }
    }

    private async IAsyncEnumerable<AgentEvent> WatchWithContinuationAsync(
        AiRobotAgentRunOptions options, DateTimeOffset baseline,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(options.PendingReceivedText))
            yield return new AgentEvent(1, baseline.AddTicks(1), AgentEventType.CwDecoded,
                "Operator continued the current conversation.", 0,
                new AgentDecodedCwMessage(options.PendingReceivedText, 0, options.WordsPerMinute, 0, options.FrequencyHz));
        await foreach (AgentEvent item in agent.WatchRobotEventsAsync(baseline, cancellationToken).ConfigureAwait(false))
            yield return item;
    }

    private static bool IsAddressedClosing(
        string text,
        string localCallsign,
        string remoteCallsign)
    {
        if (!CqMessageParser.ContainsCallsign(text, localCallsign) ||
            !CqMessageParser.ContainsCallsign(text, remoteCallsign))
        {
            return false;
        }

        return text.ToUpperInvariant()
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Any(static token => token is "73" or "SK");
    }

    private static TimeSpan MaxZero(TimeSpan value) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : value;

    private void ValidateOptions(AiRobotAgentRunOptions options)
    {
        string remoteCallsign = options.RemoteCallsign?.Trim() ?? string.Empty;
        if (options.RfPowerLevel is < 0 or > AgentProtocol.MaximumRfPowerLevel ||
            options.WordsPerMinute is < AgentProtocol.MinimumCwWordsPerMinute or
                > AgentProtocol.MaximumCwWordsPerMinute ||
            options.SessionDurationSeconds is < 30 ||
            (options.ExistingLeaseToken is null
                ? options.SessionDurationSeconds > 240
                : options.SessionDurationSeconds > AgentProtocol.MaximumQsoRobotSessionDurationSeconds) ||
            options.MaximumMessages < 1 || options.MaximumMessages > (!stopHandledByHost || options.ExistingLeaseToken is null
                ? AgentProtocol.MaximumStandardQsoRobotMessagesPerArm : AgentProtocol.MaximumAutomaticTransmissionsPerSession) ||
            options.MaximumHistoryTurns is < 1 or > 20 ||
            options.MaximumCqCalls is < 1 or > 3 ||
            options.ListenBeforeTransmitSeconds is < 0 or > 3_600 ||
            options.ReplyWaitSeconds is < 5 or > 120 ||
            options.ListenBetweenCqCyclesSeconds is < 5 or > 7_200 ||
            options.WorkedBeforeWindowHours is < 0 or
                > WorkedBeforePolicy.MaximumPersistedWindowHours ||
            options.CooldownSeconds is < 1 or > 300 ||
            (options.InitiateCq && remoteCallsign.Length > 0) ||
            (remoteCallsign.Length > 0 && (remoteCallsign.Length is < 3 or > 16)) ||
            remoteCallsign.Any(static character => !char.IsAsciiLetterOrDigit(character) && character != '/'))
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
    }

    private AiRobotSession CreateSession(
        OperatorProfile profile,
        string remoteCallsign,
        int maximumHistoryTurns) =>
        new(
            profile,
            remoteCallsign,
            provider,
            disclosure,
            options: new AiRobotSessionOptions
            {
                MaximumHistoryTurns = maximumHistoryTurns,
                AcceptGeneralCqFromRemote = true
            });

    private static bool TryResolveRemoteCallsign(
        string receivedText,
        string ownCallsign,
        out string? remoteCallsign) =>
        CqMessageParser.TryGetCallingStation(receivedText, out remoteCallsign) ||
        CqMessageParser.TryGetRemoteStation(receivedText, ownCallsign, out remoteCallsign);

    private ValueTask ReportProgressAsync(
        AiRobotAgentProgress progress,
        CancellationToken cancellationToken) =>
        progressSink?.ReportAsync(progress, cancellationToken) ?? ValueTask.CompletedTask;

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
