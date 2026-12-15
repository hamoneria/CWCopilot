using CWCopilot.AI;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.Runtime.Ai;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.Agent;

public sealed partial class StationSessionService
{
    private TimeProvider Clock => clock;
    private AgentWorkedBeforeService WorkedBefore => workedBefore;
    private async ValueTask RecordAiAttemptAsync(AiProviderAttempt attempt, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureWritable();
            _snapshot = _snapshot! with { AiRequestsUsed = attempt.RequestsUsed, AiRequestsRemaining = attempt.RequestsRemaining };
            await PersistAsync(token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
        await RecordDecisionAsync(attempt.Code, ExplainDecision(attempt.Code), null, token).ConfigureAwait(false);
    }
    private async Task CloseWindowAtAsync(AutomationPolicy policy, DateTimeOffset closes, CancellationToken token)
    {
        TimeSpan remaining = closes - clock.GetUtcNow();
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining, clock, token).ConfigureAwait(false);
        policy.CloseWindow();
    }
    private async Task RecordDecisionAsync(string code, string explanation, string? callsign, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureWritable();
            IReadOnlyList<StationAutomationDecision> previous = _snapshot!.Decisions ?? [];
            // Повторяющиеся heartbeat-решения не вытесняют полезную историю.
            if (previous.Count > 0 && previous[^1] is var last && last.Code == code && last.Callsign == callsign &&
                last.Explanation == explanation && clock.GetUtcNow() - last.TimestampUtc < TimeSpan.FromSeconds(10)) return;
            long sequence = previous.Count == 0 ? 1 : checked(previous[^1].Sequence + 1);
            _snapshot = _snapshot with
            {
                Decisions = Array.AsReadOnly(previous.Append(
                new(sequence, clock.GetUtcNow(), code, explanation, callsign)).TakeLast(256).ToArray())
            };
            await PersistAsync(token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<StationAutomationInterval?> WaitForWindowAsync(string lease, StationAutomationSettings settings,
        DateTimeOffset sessionEnd, DateTimeOffset notBefore, RobotSessionControl control, CancellationToken token)
    {
        while (clock.GetUtcNow() < sessionEnd)
        {
            token.ThrowIfCancellationRequested();
            if (control.HandoffRequested || control.StopAfterCurrentQsoRequested) return null;
            DateTimeOffset now = clock.GetUtcNow();
            StationAutomationInterval? interval = StationAutomationSchedulePolicy.Next(settings.Schedule, now > notBefore ? now : notBefore);
            if (interval is null || interval.OpensAtUtc >= sessionEnd)
            {
                await RecordDecisionAsync("schedule_no_window", "В оставшееся время подтверждённой сессии нет разрешённых окон работы.", null, token)
                    .ConfigureAwait(false);
                return null;
            }
            if (now >= interval.OpensAtUtc && now >= notBefore)
                return interval with { ClosesAtUtc = interval.ClosesAtUtc < sessionEnd ? interval.ClosesAtUtc : sessionEnd };
            DateTimeOffset wakeAt = interval.OpensAtUtc > notBefore ? interval.OpensAtUtc : notBefore;
            TimeSpan delay = wakeAt - clock.GetUtcNow();
            if (delay <= TimeSpan.Zero) continue;
            if (delay > TimeSpan.FromSeconds(120)) delay = TimeSpan.FromSeconds(120);
            using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            // Таймер ставится до публикации ожидания: сохранение состояния не сдвигает открытие окна.
            Task timer = Task.Delay(delay, clock, wait.Token);
            try
            {
                await RecordProgressAsync("schedule_waiting", wakeAt, null, null, null, null, 0, 1,
                    "Передачи начнутся только внутри разрешённого окна; приём остаётся доступен.", token).ConfigureAwait(false);
                await RecordDecisionAsync("schedule_waiting", "Ожидаем следующее разрешённое окно работы.", null, token).ConfigureAwait(false);
                _ = leases.Renew(lease, 300);
                await Task.WhenAny(timer, control.HandoffRequestedTask, control.StopAfterCurrentQsoRequestedTask).ConfigureAwait(false);
            }
            finally { await wait.CancelAsync().ConfigureAwait(false); }
            token.ThrowIfCancellationRequested();
        }
        return null;
    }

    private async Task ResetForNextWindowAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            _assistant?.Reset();
            ClearContact();
            BreakReception();
            _snapshot = _snapshot! with
            {
                DraftText = "",
                QsoStartedAtUtc = null,
                Logged = false,
                RemoteCallsign = null,
                RunState = StationSessionRunState.Running,
                ErrorCode = null
            };
            ApplyAssistant();
            await PersistAsync(token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private sealed class AutomationPolicy(StationSessionService owner, StationAutomationSettings settings,
        RobotSessionControl control, DateTimeOffset windowEnd) : IRobotAutomationPolicy
    {
        private int _windowEnded;
        public bool WindowEnded => Volatile.Read(ref _windowEnded) != 0;
        public bool BudgetExhausted { get; private set; }
        public void CloseWindow()
        {
            Interlocked.Exchange(ref _windowEnded, 1);
            control.RequestHandoff();
        }

        public bool AllowsCorrespondent(string callsign) =>
            settings.Correspondents?.ExcludedCallsigns.Any(value =>
                CallsignIdentity.NormalizeBase(value) == CallsignIdentity.NormalizeBase(callsign)) != true;

        public async Task BeforeTransmitAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref owner._automaticTransmitAttempts) >= settings.MaximumTotalTransmissions)
            {
                BudgetExhausted = true;
                await owner.RecordDecisionAsync("transmission_limit_reached", "Достигнут общий лимит автоматических передач этой сессии.",
                    null, cancellationToken).ConfigureAwait(false);
                control.RequestHandoff();
                control.HandoffToken.ThrowIfCancellationRequested();
            }
            if (owner.Clock.GetUtcNow() + duration + TimeSpan.FromSeconds(3) >= windowEnd)
            {
                await owner.RecordDecisionAsync("schedule_tx_deferred",
                    "Передача не помещается в оставшееся окно работы. Продолжим приём и дождёмся следующего окна.",
                    null, cancellationToken).ConfigureAwait(false);
                CloseWindow();
                control.HandoffToken.ThrowIfCancellationRequested();
            }
        }

        public async Task<string?> SelectReceivedTurnAsync(string text, long frequencyHz, CancellationToken cancellationToken)
        {
            StationCorrespondentRules? rules = settings.Correspondents;
            if (rules is null) return text;
            bool prioritize = rules.PriorityCallsigns.Count > 0;
            if (prioritize)
                await Task.Delay(TimeSpan.FromMilliseconds(1500), owner.Clock, cancellationToken).ConfigureAwait(false);
            List<(string Text, string Call, int Rank)> candidates = [];
            await owner._gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (owner._operator is null) return null;
                List<string> turns = [text];
                if (prioritize)
                {
                    DateTimeOffset cutoff = owner.Clock.GetUtcNow().AddSeconds(-4);
                    turns.AddRange(owner._snapshot!.History.Where(item => item.IsReceived && item.Confirmed &&
                        item.Sequence > owner._receptionBoundary && item.FrequencyHz == frequencyHz && item.TimestampUtc >= cutoff && StandardQsoAssistant.HasTurnEnd(item.Text))
                        .Select(item => owner.AssembleReceivedTurn(owner._snapshot.History, item.Sequence)));
                }
                HashSet<string> seen = new(StringComparer.Ordinal);
                foreach (string turn in turns)
                {
                    if (!CqMessageParser.IsOpenCq(turn)) continue;
                    StandardQsoAssistant parser = new(owner._operator, allowDirectedStart: true, requireTurnEnd: true);
                    QsoSuggestion? suggestion = parser.ProcessReceived(turn);
                    if (suggestion is null) continue;
                    string call = CallsignIdentity.NormalizeBase(suggestion.RemoteCallsign);
                    if (!seen.Add(call)) continue;
                    int rank = rules.PriorityCallsigns.ToList().FindIndex(value => CallsignIdentity.NormalizeBase(value) == call);
                    candidates.Add((turn, call, rank < 0 ? int.MaxValue : rank));
                }
            }
            finally { owner._gate.Release(); }
            HashSet<string> excluded = rules.ExcludedCallsigns.Select(CallsignIdentity.NormalizeBase).ToHashSet(StringComparer.Ordinal);
            foreach (var candidate in candidates.OrderBy(static item => item.Rank))
            {
                if (excluded.Contains(candidate.Call))
                {
                    await owner.RecordDecisionAsync("correspondent_excluded", "Позывной находится в списке исключений; автомат не отвечает.",
                        candidate.Call, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                WorkedBeforeResponse check = await owner.WorkedBefore.CheckAsync(new(candidate.Call, frequencyHz,
                    settings.WorkedBeforeWindowHours, Scope: rules.RepeatScope), cancellationToken).ConfigureAwait(false);
                if (!check.AutomaticReplyAllowed)
                {
                    await owner.RecordDecisionAsync("repeat_qso_skipped", "Повторное QSO ограничено настройками журнала или корреспондент уже занят другой сессией.",
                        candidate.Call, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                await owner.RecordDecisionAsync("correspondent_selected", candidate.Rank == int.MaxValue
                    ? "Выбран первый доступный корреспондент из уверенно принятых сообщений."
                    : $"Выбран корреспондент с приоритетом {candidate.Rank + 1} среди недавно принятых вызовов.",
                    candidate.Call, cancellationToken).ConfigureAwait(false);
                return candidate.Text;
            }
            return null;
        }
    }

    private sealed class QsoAudit(StationSessionService owner) : IQsoRobotAgentAuditSink
    {
        public ValueTask AppendEventAsync(QsoRobotAgentAuditEvent auditEvent, CancellationToken cancellationToken = default) =>
            new(owner.RecordDecisionAsync(auditEvent.AgentAccepted && auditEvent.RadioStateRestored ? "tx_confirmed" : "tx_rejected",
                auditEvent.AgentAccepted && auditEvent.RadioStateRestored ? "Передача завершена; возврат трансивера в приём подтверждён."
                    : ExplainDecision(auditEvent.PolicyDecision), null, cancellationToken));
    }

    private sealed class AiAudit(StationSessionService owner) : IAiRobotAgentAuditSink
    {
        public ValueTask AppendEventAsync(AiRobotAgentAuditEvent auditEvent, CancellationToken cancellationToken = default) =>
            new(owner.RecordDecisionAsync(auditEvent.AgentAccepted && auditEvent.RadioStateRestored ? "ai_tx_confirmed" : "ai_decision",
                auditEvent.AgentAccepted && auditEvent.RadioStateRestored ? "Ответ AI передан; возврат трансивера в приём подтверждён."
                    : ExplainDecision(auditEvent.AgentPolicyDecision is "allowed" or "not_requested"
                        ? auditEvent.AiDecision : auditEvent.AgentPolicyDecision), null, cancellationToken));
    }

    private static string ExplainDecision(string code) => code switch
    {
        "stop_requested" or "stopped" => "Автомат остановлен командой STOP или завершением работы сервера.",
        "mode_handoff" => "Автомат передал управление оператору после текущей передачи.",
        "operator_lock" or "agent_capability_lock" => "Автоматическая передача не разрешена оператором или настройками станции.",
        "operator_profile_missing" => "Для передачи необходимо сохранить позывной оператора.",
        "radio_not_ready" => "Трансивер не подтвердил частоту, режим CW или готовность к передаче.",
        "receive_pipeline_unhealthy" or "audio_resume_failed" => "Приём аудио не работает; автоматическая передача остановлена.",
        "frequency_outside_cw_segment" => "Частота находится вне рекомендованного участка CW.",
        "rf_power_limit" => "Мощность превышает разрешённый предел станции.",
        "message_length_limit" or "body_too_long" or "message_too_long" => "Ответ слишком длинный для одной автоматической передачи.",
        "message_duration_limit" or "duration_too_long" => "Расчётная длительность передачи превышает разрешённый предел.",
        "attempt_limit" or "transmission_limit_reached" => "Достигнуто заданное число автоматических передач.",
        "message_limit_reached" => "Достигнут лимит сообщений AI за всю подтверждённую сессию. Приём продолжается; новый запуск требует подтверждения.",
        "session_timeout" => "Истекло подтверждённое время работы автомата.",
        "schedule_finished" => "В подтверждённое время сессии больше нет разрешённых окон работы.",
        "outside_time_window" => "Сейчас передачи не разрешены расписанием.",
        "empty_reply" => "AI не подготовил ответ для передачи.",
        "ai_request_started" => "Запрос AI учтён в лимите сессии; ожидаем ответ провайдера.",
        "ai_request_retry" => "Повторяем временно неудавшийся запрос AI; повтор также учитывается в общем лимите.",
        "ai_request_limit_reached" => "Достигнут лимит запросов AI. Автомат остановлен; приём продолжается. Новый запуск требует подтверждения.",
        "authentication_failed" => "Провайдер AI отклонил ключ или разрешения. Проверьте настройки AI на сервере.",
        "endpoint_not_found" => "Не найдена модель или адрес AI. Проверьте настройки провайдера.",
        "rate_limited" => "Провайдер временно ограничил запросы. После разрешённых повторов автомат остановится.",
        "provider_timeout" or "request_timeout" => "AI не ответил за отведённое время; передача не началась.",
        "network_failure" or "provider_unavailable" => "Провайдер AI недоступен. Ответ не передавался; приём продолжается.",
        "provider_rejected_request" or "provider_failure" or "invalid_response" => "AI не смог подготовить корректный ответ. Автомат остановлен без передачи.",
        "response_too_large" or "request_too_large" => "Ответ или запрос AI превышает разрешённый размер; передача отменена.",
        "redirect_blocked" or "request_uri_unsafe" => "Подключение AI остановлено: адрес провайдера не соответствует безопасным настройкам.",
        "not_addressed_to_session" => "Сообщение адресовано другому корреспонденту; ответа не будет.",
        "unsupported_character" or "message_not_cw_safe" => "Ответ содержит символы, которые нельзя передать выбранным CW-кодированием.",
        "callsign_in_body" => "AI добавил лишний позывной в тело ответа; передача отклонена.",
        "radio_restore_not_confirmed" => "Возврат трансивера в приём не подтверждён. Автомат остановлен.",
        "qso_completed" => "Обмен завершён, связь записана в журнал.",
        "soft_stop_completed" => "Текущая связь завершена; автомат остановлен по запросу оператора.",
        _ => $"Автомат завершил шаг с результатом «{code}»."
    };
}
