using CWCopilot.Agent.Client;
using CWCopilot.AI;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.Runtime.Ai;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.Agent;

public sealed partial class StationSessionService
{
    private async Task RunEngineAsync(string lease, Uri origin, StationSessionSnapshot initial,
        QsoAssistantSnapshot? continuing, AiConversationProviderHandle? provider, AiOperatorDisclosure? disclosure,
        AiSessionPolicyOptions? aiPolicy, RobotSessionControl control, CancellationTokenSource source, IDisposable registration)
    {
        string outcome = "stopped";
        bool completed = false;
        bool failed = false;
        int aiMessagesSent = 0;
        bool usesConversation = initial.Mode == AgentRunMode.AiRobot && aiPolicy?.ConversationStyle != "formal";
        QsoRobotAgentRunner? qsoRunner = null;
        using AiSessionPolicyProvider? limitedProvider = provider is not null && aiPolicy is not null
            ? new(provider.Provider, aiPolicy, RecordAiAttemptAsync) : null;
        try
        {
            using HttpClient http = new(new StationEngineHttpHandler(source.Token)) { Timeout = TimeSpan.FromSeconds(75) };
            AgentApiClient agent = new(http, origin, options.RobotAccessToken ?? options.AccessToken,
                clientInstance: "station-session-engine");
            StationAutomationSettings settings = initial.Automation!;
            if (settings.Schedule is not null && (continuing is null || !HasOpenContact(continuing.Phase)))
            {
                // Приём работает и до открытия окна; расписание управляет только автоматическими передачами.
                await agent.ConnectRadioAsync(lease, source.Token).ConfigureAwait(false);
                await agent.ConfigureReceiveAsync(lease, new(settings.FrequencyHz, AgentRadioMode.Cw, 1, 0), source.Token).ConfigureAwait(false);
                await agent.StartAudioMonitorAsync(lease, source.Token).ConfigureAwait(false);
            }
            DateTimeOffset sessionEnd = clock.GetUtcNow().AddSeconds(settings.SessionDurationSeconds);
            DateTimeOffset notBefore = clock.GetUtcNow();
            while (clock.GetUtcNow() < sessionEnd)
            {
                int remainingAiMessages = settings.MaximumAiMessages - aiMessagesSent;
                if (usesConversation && remainingAiMessages < 1) { outcome = "message_limit_reached"; break; }
                StationAutomationInterval? interval = await WaitForWindowAsync(lease, settings, sessionEnd, notBefore, control, source.Token)
                    .ConfigureAwait(false);
                if (interval is null) { outcome = control.HandoffRequested ? "mode_handoff" : "schedule_finished"; break; }
                int remainingSeconds = (int)Math.Ceiling((sessionEnd - clock.GetUtcNow()).TotalSeconds);
                if (remainingSeconds < 30) { outcome = "session_timeout"; break; }
                int remainingTransmissions = settings.MaximumTotalTransmissions - Volatile.Read(ref _automaticTransmitAttempts);
                if (remainingTransmissions < 1) { outcome = "transmission_limit_reached"; break; }
                using RobotSessionControl windowControl = new();
                using CancellationTokenRegistration handoff = control.HandoffToken.Register(windowControl.RequestHandoff);
                if (control.StopAfterCurrentQsoRequested) windowControl.RequestStopAfterCurrentQso();
                await _gate.WaitAsync(source.Token).ConfigureAwait(false);
                bool resumeContact = continuing is not null && HasOpenContact(continuing.Phase);
                StationAiContinuation conversation;
                try
                {
                    if (resumeContact && !FreshContact()) { outcome = "stale_contact"; break; }
                    _activeWindowControl = windowControl;
                    conversation = StationAiContext.Build(initial, _operator!.Callsign, settings.RemoteCallsign ?? initial.RemoteCallsign,
                        settings.FrequencyHz, _receptionBoundary, _tones, clock.GetUtcNow());
                }
                finally { _gate.Release(); }
                AutomationPolicy automationPolicy = new(this, settings, windowControl, interval.ClosesAtUtc);
                using CancellationTokenSource windowTimer = CancellationTokenSource.CreateLinkedTokenSource(source.Token);
                Task closeWindow = CloseWindowAtAsync(automationPolicy, interval.ClosesAtUtc, windowTimer.Token);
                try
                {
                    await RecordDecisionAsync("schedule_window_open", "Рабочее окно открыто; перед каждой передачей проверяется оставшееся время.", null, source.Token)
                    .ConfigureAwait(false);
                    if (initial.Mode == AgentRunMode.QsoRobot || aiPolicy?.ConversationStyle == "formal")
                    {
                        QsoProgress progress = new(this);
                        qsoRunner = new(agent, clock, auditSink: new QsoAudit(this), progressSink: progress, sessionControl: windowControl,
                        continuingSession: continuing is null ? null : StandardQsoAssistant.RestoreState(continuing.Operator, continuing),
                        automationPolicy: automationPolicy, stopHandledByHost: true, requireContinuousReceive: resumeContact);
                        progress.Runner = qsoRunner;
                        QsoRobotAgentRunResult result = await qsoRunner.RunAsync(new(settings.FrequencyHz,
                        settings.RfPowerLevel, settings.WordsPerMinute, remainingSeconds, settings.InitiateCq,
                        settings.MaximumCqCalls, settings.ListenBeforeTransmitSeconds, settings.ReplyWaitSeconds,
                        settings.ListenBetweenCqCyclesSeconds, remainingTransmissions,
                        settings.ContinueAfterCompletedQso, lease, settings.HumanizedTiming, settings.TimingSeed,
                        settings.WorkedBeforeWindowHours, settings.ExchangeTimeoutSeconds, settings.ClosingTimeoutSeconds,
                        settings.MaximumPhaseRetries, settings.CooldownSeconds, initial.QsoStartedAtUtc,
                        null,
                        settings.Correspondents?.RepeatScope ?? RepeatQsoScope.SameBand), source.Token).ConfigureAwait(false);
                        completed = result.Completed;
                        outcome = result.Outcome;
                    }
                    else
                    {
                        AiRobotAgentRunner runner = new(agent, limitedProvider!, disclosure!, clock,
                        auditSink: new AiAudit(this), progressSink: new AiProgress(this), sessionControl: windowControl,
                        automationPolicy: automationPolicy, stopHandledByHost: true, requireContinuousReceive: resumeContact);
                        string? selectedRemote = settings.RemoteCallsign ?? initial.RemoteCallsign;
                        AiRobotAgentRunResult result = await runner.RunAsync(new(settings.FrequencyHz, selectedRemote,
                        settings.RfPowerLevel, settings.WordsPerMinute, remainingSeconds,
                        remainingAiMessages, settings.MaximumAiHistoryTurns, lease, settings.HumanizedTiming,
                        settings.TimingSeed, settings.InitiateCq, settings.MaximumCqCalls, settings.ListenBeforeTransmitSeconds,
                        settings.ReplyWaitSeconds, settings.ListenBetweenCqCyclesSeconds, settings.WorkedBeforeWindowHours,
                        settings.CooldownSeconds, conversation.History, conversation.PendingReceivedText,
                        settings.Correspondents?.RepeatScope ?? RepeatQsoScope.SameBand), source.Token).ConfigureAwait(false);
                        completed = result.Completed;
                        outcome = result.Outcome;
                        aiMessagesSent += result.MessagesSent;
                    }
                }
                finally
                {
                    await windowTimer.CancelAsync().ConfigureAwait(false);
                    try { await closeWindow.ConfigureAwait(false); }
                    catch (OperationCanceledException) when (windowTimer.IsCancellationRequested) { }
                    await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                    try { _activeWindowControl = null; }
                    finally { _gate.Release(); }
                }
                if (usesConversation && aiMessagesSent >= settings.MaximumAiMessages)
                {
                    if (!completed) outcome = "message_limit_reached";
                    break;
                }
                if (automationPolicy.BudgetExhausted) { outcome = "transmission_limit_reached"; break; }
                if (!automationPolicy.WindowEnded || control.HandoffRequested || control.StopAfterCurrentQsoRequested ||
                    source.IsCancellationRequested || settings.Schedule is null) break;
                await RecordDecisionAsync("schedule_window_closed", "Окно работы завершено. Незаконченное QSO сброшено; следующая связь начнётся в новом окне.",
                    null, source.Token).ConfigureAwait(false);
                await ResetForNextWindowAsync(source.Token).ConfigureAwait(false);
                // Завершённый runner больше не должен вернуть старую фазу в finally.
                qsoRunner = null;
                continuing = null;
                initial = await GetSnapshotAsync(source.Token).ConfigureAwait(false);
                notBefore = interval.ClosesAtUtc;
            }
        }
        catch (OperationCanceledException) { outcome = "stopped"; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            failed = true;
            outcome = exception is AiProviderException ai ? ai.Code : "automation_failed";
        }
        finally
        {
            arm.Disarm();
            leases.Release(lease);
            registration.Dispose();
            provider?.Dispose();
            if (!_blocked)
            {
                try { await RecordDecisionAsync(outcome, ExplainDecision(outcome), null, CancellationToken.None).ConfigureAwait(false); }
                catch (InvalidOperationException) { }
            }
            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                // RunAsync уже завершён: теперь Session можно читать без конкурентного изменения.
                if (qsoRunner?.Session is { } finalAssistant)
                {
                    QsoAssistantSnapshot state = finalAssistant.ExportState();
                    _assistant = StandardQsoAssistant.RestoreState(state.Operator, state);
                    ApplyAssistant();
                }
                if (!_blocked)
                {
                    bool unsafeRadio = runtime.GetSnapshot(leases.GetSummary()).Radio.IsTransmitting;
                    _snapshot = _snapshot! with
                    {
                        RunState = failed || unsafeRadio ? StationSessionRunState.Faulted
                            : completed && _assistant?.Phase == QsoPhase.Completed ? StationSessionRunState.Completed
                            : StationSessionRunState.Paused,
                        Stage = outcome,
                        DeadlineUtc = null,
                        TransmitStartedAtUtc = unsafeRadio ? _snapshot.TransmitStartedAtUtc : null,
                        TransmitText = unsafeRadio ? _snapshot.TransmitText : null,
                        ErrorCode = unsafeRadio ? "safe_rx_unconfirmed" : failed || outcome is "ai_request_limit_reached" or
                            "provider_timeout" or "provider_failure" or "authentication_failed" or "rate_limited" or
                            "request_timeout" or "network_failure" or "provider_unavailable" or "provider_rejected_request" or
                            "invalid_response" or "endpoint_not_found" ? outcome : null
                    };
                    try { await PersistAsync(CancellationToken.None).ConfigureAwait(false); }
                    catch (InvalidOperationException) { /* Состояние Faulted уже установлено PersistAsync. */ }
                }
                _control = null;
                _engineCancellation = null;
            }
            finally
            {
                _gate.Release();
                control.Dispose();
                source.Dispose();
            }
        }
    }

    private sealed class StationEngineHttpHandler(CancellationToken automationStopped)
        : DelegatingHandler(new SocketsHttpHandler { UseProxy = false })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // При STOP/закрытии host аппаратная остановка выполняется локальным сервисом.
            // Cleanup runner не должен ждать HTTP к серверу, который уже прекращает обработку запросов.
            automationStopped.ThrowIfCancellationRequested();
            // Сам STOP отменяет автомат. Его собственный ответ нужен для честного результата остановки.
            if (request.RequestUri?.AbsolutePath == "/api/v1/control/stop")
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, automationStopped);
            linked.Token.ThrowIfCancellationRequested();
            return await base.SendAsync(request, linked.Token).ConfigureAwait(false);
        }
    }

    private async ValueTask RecordProgressAsync(string stage, DateTimeOffset? deadline, string? transmitText,
        string? remoteCallsign, QsoAssistantSnapshot? formal, DateTimeOffset? qsoStartedAtUtc, int cqCalls, int cqCycle, string? detail, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureWritable();
            if (formal is not null)
            {
                _assistant = StandardQsoAssistant.RestoreState(formal.Operator, formal);
                if (formal.Phase == QsoPhase.Listening) ClearContact();
                else if (formal.RemoteCallsign is { } selectedCall && _automation is { } active)
                {
                    StationSessionExchange? source = _snapshot!.History.LastOrDefault(item =>
                        item.Confirmed && item.IsReceived && item.FrequencyHz == active.FrequencyHz &&
                        item.Sequence > _receptionBoundary && CqMessageParser.ContainsCallsign(item.Text, selectedCall));
                    if (source is not null)
                    {
                        _qsoFrequency = source.FrequencyHz;
                        if (_tones.TryGetValue(source.Sequence, out double tone)) _qsoTone = tone;
                        if (_lastContact is null || source.TimestampUtc > _lastContact) _lastContact = source.TimestampUtc;
                    }
                }
                ApplyAssistant();
            }
            else if (_snapshot!.Mode == AgentRunMode.AiRobot && remoteCallsign is not null && _operator is not null &&
                !string.Equals(_assistant?.RemoteCallsign, remoteCallsign, StringComparison.OrdinalIgnoreCase))
            {
                // Выбор принадлежит AI runner. Ранний, менее приоритетный CQ не должен остаться в формальной модели.
                if (_assistant?.RemoteCallsign is not null || _assistant?.Phase != QsoPhase.AwaitingCallAnswer)
                    _assistant = new(_operator, allowDirectedStart: true, requireTurnEnd: true);
                StationSessionExchange? selected = _snapshot.History.LastOrDefault(item => item.IsReceived && item.Confirmed &&
                    item.FrequencyHz == _automation!.FrequencyHz && StandardQsoAssistant.HasTurnEnd(item.Text) &&
                    StationAiContext.BelongsToConversation(AssembleReceivedTurn(_snapshot.History, item.Sequence), _operator.Callsign, remoteCallsign));
                if (selected is not null)
                {
                    _assistant!.ProcessReceived(AssembleReceivedTurn(_snapshot.History, selected.Sequence));
                    _snapshot = _snapshot with { QsoStartedAtUtc = selected.TimestampUtc, Logged = false };
                }
                ApplyAssistant();
            }
            bool pausing = _snapshot!.RunState == StationSessionRunState.Pausing;
            _snapshot = _snapshot with
            {
                RunState = pausing ? StationSessionRunState.Pausing : StationSessionRunState.Running,
                QsoStartedAtUtc = qsoStartedAtUtc ?? _snapshot.QsoStartedAtUtc,
                Stage = pausing ? _snapshot.Stage : stage,
                DeadlineUtc = deadline,
                StageStartedAtUtc = stage == _snapshot.Stage ? _snapshot.StageStartedAtUtc : clock.GetUtcNow(),
                CqCallsSent = cqCalls,
                CqCycleNumber = cqCycle,
                StageDetail = detail,
                RemoteCallsign = remoteCallsign ?? _assistant?.RemoteCallsign ?? _snapshot.RemoteCallsign,
                DraftText = transmitText ?? _assistant?.PendingSuggestion?.Text ?? _snapshot.DraftText
            };
            if (_assistant?.Phase != QsoPhase.Listening && _snapshot.QsoStartedAtUtc is null)
                _snapshot = _snapshot with { QsoStartedAtUtc = clock.GetUtcNow() };
            if (formal?.Phase == QsoPhase.Listening && _snapshot.Logged)
                _snapshot = _snapshot with { QsoStartedAtUtc = null, Logged = false };
            await PersistAsync(token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private sealed class QsoProgress(StationSessionService owner) : IQsoRobotAgentProgressSink
    {
        public QsoRobotAgentRunner? Runner { get; set; }
        public ValueTask ReportAsync(QsoRobotAgentProgress progress, CancellationToken cancellationToken = default) =>
            owner.RecordProgressAsync(progress.Stage, progress.DeadlineUtc, progress.TransmitText,
                progress.RemoteCallsign, Runner?.Session?.ExportState(), Runner?.QsoStartedAtUtc,
                progress.CqCallsSent, progress.CqCycleNumber, progress.Detail, cancellationToken);
    }

    private sealed class AiProgress(StationSessionService owner) : IAiRobotAgentProgressSink
    {
        public ValueTask ReportAsync(AiRobotAgentProgress progress, CancellationToken cancellationToken = default) =>
            owner.RecordProgressAsync(progress.Phase, progress.DeadlineUtc, progress.TransmitText,
                progress.RemoteCallsign, null, null, progress.CqCallsSent, progress.CqCycleNumber, progress.Detail, cancellationToken);
    }
}
