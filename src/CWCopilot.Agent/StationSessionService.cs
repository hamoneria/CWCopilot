using CWCopilot.Agent.Client;
using CWCopilot.AI;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Runtime.Ai;
using CWCopilot.Runtime.Qso;
using CWCopilot.Storage.Settings;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace CWCopilot.Agent;

public sealed class StationSessionConflictException : InvalidOperationException
{
    public StationSessionConflictException() : base("Состояние станции изменилось. Обновите его и повторите действие.") { }
}

internal sealed class StationSessionActionException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

/// <summary>Сессия принадлежит станции. Окна и браузеры читают снимки, но не владеют циклом автомата.</summary>
public sealed partial class StationSessionService(
    AgentStationProfileStore profiles,
    StationSessionStore store,
    AgentStationLogbookStore logbook,
    OperatorLeaseManager leases,
    AgentTransmissionGuard transmissions,
    QsoRobotArmManager arm,
    AgentRuntimeState runtime,
    AgentEventHub events,
    AgentAutomationCancellation cancellation,
    AgentAiSettingsService aiSettings,
    AgentWorkedBeforeService workedBefore,
    AgentOptions options,
    CWCopilotDataPaths paths,
    IServer server,
    TimeProvider clock,
    IHostApplicationLifetime lifetime) : BackgroundService
{
    private static readonly System.Text.Json.JsonSerializerOptions ImportedSettingsJson = new(System.Text.Json.JsonSerializerDefaults.Web)
    { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false) } };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private StationSessionSnapshot? _snapshot;
    private StandardQsoAssistant? _assistant;
    private readonly Dictionary<long, double> _tones = [];
    private long _receptionBoundary;
    private long? _qsoFrequency;
    private double? _qsoTone;
    private DateTimeOffset? _lastContact;
    private bool _canUseShortReply;
    private bool _manualOnlyCall;

    private void ClearContact(bool discardHistory = false)
    {
        _manualOnlyCall = false;
        _qsoFrequency = null;
        _qsoTone = null;
        _lastContact = null;
        _canUseShortReply = false;
        if (discardHistory)
        {
            _tones.Clear();
            _receptionBoundary = 0;
        }
    }

    private void BreakReception()
    {
        _receptionBoundary = _snapshot is { History.Count: > 0 } ? _snapshot.History[^1].Sequence : 0;
        _canUseShortReply = false;
        _lastContact = null;
    }

    private bool SameSignal(long frequency, double tone) =>
        (_qsoFrequency is null || _qsoFrequency == frequency) &&
        (_qsoTone is null || Math.Abs(_qsoTone.Value - tone) <= CwReceiveGuard.ToneToleranceHz);

    // Собственный CQ без ответа ещё не устанавливает связь с корреспондентом.
    private static bool HasOpenContact(QsoPhase phase) => phase is not (QsoPhase.Listening or QsoPhase.Completed
        or QsoPhase.AwaitingCqTransmissionConfirmation or QsoPhase.AwaitingCallAnswer);

    private bool FreshContact() => _lastContact is { } last &&
        CwReceiveGuard.IsRecent(clock.GetUtcNow(), last, CwReceiveGuard.ReplyAge);
    private OperatorProfile? _operator;
    private StationAutomationSettings? _automation;
    private StationQsoLogOwner _logOwner;
    private int _automaticTransmitAttempts;
    private CancellationTokenSource? _engineCancellation;
    private RobotSessionControl? _control;
    private RobotSessionControl? _activeWindowControl;
    private Task? _engine;
    private volatile bool _blocked;
    private volatile bool _ready;
    public bool IsReady => _ready && !lifetime.ApplicationStopping.IsCancellationRequested;
    public bool AutomationActive => _engine is { IsCompleted: false };

    public async Task<StationSessionSnapshot> GetSnapshotAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            return Current();
        }
        finally { _gate.Release(); }
    }

    public async Task<StationSessionSnapshot> UpdateAsync(string lease, UpdateStationSessionRequest request, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            EnsureEditable(lease, request.ExpectedRevision);
            string? preservedDraft = !request.ResetQso && !request.PrepareCq && request.SelectedReceiveSequence is null
                ? _snapshot!.DraftText : null;
            if (request.Mode == AgentRunMode.SemiAutomatic && _snapshot!.Mode != AgentRunMode.SemiAutomatic &&
                string.IsNullOrWhiteSpace(preservedDraft)) preservedDraft = null;
            if (!Enum.IsDefined(request.Mode) || request.DraftText is { Length: > StationSessionStore.MaximumTextLength })
                throw new ArgumentException("Некорректный режим или слишком длинный текст передачи.");
            if (request.DraftText?.Any(static c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) == true)
                throw new ArgumentException("Текст передачи содержит недопустимые символы.");
            if ((request.Mode != AgentRunMode.Manual || request.PrepareCq || request.SelectedReceiveSequence is not null) && _operator is null)
                throw new StationSessionActionException("session_operator_required", "Сначала сохраните позывной оператора.");
            if (_snapshot!.TransmitText is not null && (request.PrepareCq || request.ResetQso || request.SelectedReceiveSequence is not null))
                throw new InvalidOperationException("Дождитесь окончания передачи перед началом нового QSO.");
            StationSessionExchange? received = null;
            if (request.SelectedReceiveSequence is { } sequence)
            {
                if (request.PrepareCq || request.ResetQso)
                    throw new ArgumentException("Выберите одно действие: ответ на сообщение или новый общий вызов.");
                received = _snapshot.History.FirstOrDefault(item => item.Sequence == sequence && item.IsReceived && item.Confirmed)
                    ?? throw new ArgumentException("Выбранное сообщение больше недоступно. Обновите историю станции.");
            }
            if (request.Automation is { } automation)
            {
                StationSessionStore.ValidateAutomation(automation);
            }
            token.ThrowIfCancellationRequested();
            bool nextCq = request.PrepareCq && _snapshot.Logged && _assistant?.Phase == QsoPhase.Completed;
            if (request.ResetQso || nextCq)
            {
                _assistant?.Reset();
                ClearContact(request.ResetQso);
                _snapshot = _snapshot! with
                {
                    DraftText = "",
                    QsoStartedAtUtc = null,
                    Logged = false,
                    History = request.ResetQso ? Array.Empty<StationSessionExchange>() : _snapshot.History,
                    RunState = StationSessionRunState.Idle
                };
            }
            if (request.PrepareCq)
            {
                if (_assistant is null) throw new StationSessionActionException("session_operator_required", "Сначала сохраните позывной оператора.");
                _snapshot = _snapshot! with { DraftText = _assistant.PrepareOutgoingCq().Text, Logged = false };
            }
            if (received is not null)
            {
                bool choose = _assistant is null || _assistant.Phase is QsoPhase.Listening or QsoPhase.Completed
                    or QsoPhase.AwaitingCallReplyConfirmation;
                string turn = AssembleReceivedTurn(_snapshot.History, received.Sequence);
                StandardQsoAssistant target = choose
                    ? new(_operator!, allowDirectedStart: true, requireTurnEnd: true) : _assistant!;
                if (!choose && (_qsoFrequency != received.FrequencyHz ||
                    !CqMessageParser.TryGetRemoteStation(turn, _operator!.Callsign, out string? other) ||
                    target.RemoteCallsign is { } current && current != other))
                    throw new InvalidOperationException("Выбрана другая связь. Завершите или сбросьте текущее QSO.");
                if (target.ProcessReceived(turn) is null)
                    throw new InvalidOperationException("В выбранной реплике нет однозначного вызова или ответа.");
                _assistant = target;
                if (choose) _manualOnlyCall = !CqMessageParser.IsOpenCq(turn) || received.Sequence <= _receptionBoundary;
                _qsoFrequency = received.FrequencyHz;
                _qsoTone = _tones.TryGetValue(received.Sequence, out double selectedTone) ? selectedTone : null;
                _lastContact = received.TimestampUtc;
                _canUseShortReply = false;
                _snapshot = _snapshot with { Logged = false, QsoStartedAtUtc = choose ? received.TimestampUtc : _snapshot.QsoStartedAtUtc ?? received.TimestampUtc };
            }
            if (request.DraftText is { } draft)
            {
                if (_assistant?.PendingSuggestion is not null && _assistant.MatchesPendingPurpose(draft))
                    _assistant.UpdatePendingText(draft);
                _snapshot = _snapshot! with { DraftText = draft };
            }
            _snapshot = _snapshot! with
            {
                Mode = request.Mode,
                ErrorCode = null,
                Stage = _snapshot.TransmitText is not null ? _snapshot.Stage :
                    _assistant?.PendingSuggestion is null ? "listening" : "ready_to_send",
                StageDetail = _snapshot.TransmitText is not null ? _snapshot.StageDetail : null
            };
            if (request.Mode is AgentRunMode.Manual or AgentRunMode.SemiAutomatic)
                _logOwner = StationQsoLogOwner.StationAssistant;
            _automation = request.Automation ?? _automation;
            ApplyAssistant();
            if ((request.DraftText ?? preservedDraft) is { } explicitDraft) _snapshot = _snapshot! with { DraftText = explicitDraft };
            // После изменения состояния обрыв клиента не должен оставить прежнюю версию на диске.
            await PersistAsync(CancellationToken.None).ConfigureAwait(false);
            runtime.SetRunMode(request.Mode, leases.GetSummary());
            return Current();
        }
        finally { _gate.Release(); }
    }

    public async Task<StationSessionSnapshot> StartAsync(string lease, StartStationSessionRequest request, CancellationToken token)
    {
        long stopGeneration = cancellation.Generation;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        AiConversationProviderHandle? provider = null;
        try
        {
            if (lifetime.ApplicationStopping.IsCancellationRequested)
                throw new InvalidOperationException("Сервер станции завершает работу. Дождитесь следующего запуска перед включением автомата.");
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            EnsureEditable(lease, request.ExpectedRevision);
            if (request.Mode is not (AgentRunMode.QsoRobot or AgentRunMode.AiRobot) || !request.ConfirmAutomaticTransmit)
                throw new InvalidOperationException("Запуск автомата требует явного подтверждения автоматических передач.");
            if (_operator is null) throw new StationSessionActionException("session_operator_required", "Сначала сохраните позывной оператора.");
            if (!options.AutomaticTxCapabilityEnabled) throw new StationSessionActionException("session_automation_disabled", "Автоматические передачи на станции выключены.");
            ArgumentNullException.ThrowIfNull(request.Settings);
            StationSessionStore.ValidateAutomation(request.Settings);
            bool continuingContact = _assistant is not null && HasOpenContact(_assistant.Phase);
            if (continuingContact && _manualOnlyCall)
                throw new StationSessionActionException("session_manual_call", "Выбранный вызов требует ручного подтверждения. Сбросьте QSO перед запуском автомата.");
            if (continuingContact && (_qsoFrequency != request.Settings.FrequencyHz ||
                request.Settings.RemoteCallsign is { } requested && _assistant!.RemoteCallsign != requested))
                throw new StationSessionActionException("session_contact_changed", "Частота или корреспондент не совпадают с текущим QSO.");
            if (continuingContact && (!FreshContact() || !runtime.GetSnapshot(null).Audio.IsMonitoring))
                throw new StationSessionActionException("session_contact_stale", "Обмен устарел или приём прерывался. Продолжите вручную или сбросьте QSO.");
            if (continuingContact && _assistant!.PendingSuggestion is { } pending &&
                (!_assistant.MatchesPendingPurpose(pending.Text) ||
                 !string.IsNullOrWhiteSpace(_snapshot!.DraftText) && _snapshot.DraftText != pending.Text))
                throw new StationSessionActionException("session_edited_reply", "Проверьте изменённый ответ перед запуском автомата.");
            if ((request.Settings.RemoteCallsign ?? (continuingContact ? _assistant!.RemoteCallsign : null)) is { } directedCall &&
                (!CqMessageParser.IsStationCallsign(directedCall) || directedCall == _operator.Callsign))
                throw new InvalidOperationException("Проверьте позывной корреспондента.");
            if ((request.Settings.RemoteCallsign ?? (continuingContact ? _assistant!.RemoteCallsign : null)) is { } checkedCall &&
                request.Settings.Correspondents is { } rules &&
                rules.ExcludedCallsigns.Any(call => CallsignIdentity.NormalizeBase(call) == CallsignIdentity.NormalizeBase(checkedCall)))
                throw new StationSessionActionException("session_call_excluded", "Выбранный корреспондент находится в списке исключений автомата.");
            ActiveAgentStationProfile station = await profiles.GetActiveAsync(token).ConfigureAwait(false);
            if (station.RequiresCwAudioOutput)
                throw new StationSessionActionException("session_audio_output_required", "Для передачи CW выберите USB-аудиовыход X6100 в настройках радио.");
            RadioFrequency frequency = new(request.Settings.FrequencyHz);
            TransmitBandPolicy.EnsureAllowed(station.Hardware.AllowedTransmitBands, frequency);
            TransmitPowerLimitPolicy.EnsureWithinLimit(station.Hardware.AllowedTransmitBands,
                station.Hardware.MaximumRfPowerLevelsByBand, frequency, request.Settings.RfPowerLevel);
            if (runtime.GetSnapshot(leases.GetSummary()).Radio.IsTransmitting)
                throw new StationSessionActionException("session_tx_busy", "Сначала подтвердите возврат трансивера в приём.");
            Uri origin = GetBoundOrigin();
            AiOperatorDisclosure? disclosure = null;
            AiSessionPolicyOptions? aiPolicy = null;
            int maximumAiHistory = request.Settings.MaximumAiHistoryTurns;
            if (request.Mode == AgentRunMode.AiRobot)
            {
                AgentAiRuntimeSettings aiRuntime = await aiSettings.CreateRuntimeAsync(token).ConfigureAwait(false);
                provider = aiRuntime.Provider;
                disclosure = aiRuntime.Disclosure;
                aiPolicy = aiRuntime.Policy;
                maximumAiHistory = Math.Min(maximumAiHistory, aiRuntime.MaximumHistoryTurns);
            }
            if (_assistant?.Phase is QsoPhase.Completed or QsoPhase.AwaitingCallAnswer)
            {
                // Начинаем с обычного приёма. Черновик и история переданных CQ остаются у оператора.
                bool unansweredCq = _assistant.Phase == QsoPhase.AwaitingCallAnswer;
                _assistant.Reset();
                ClearContact();
                if (unansweredCq) BreakReception();
                _snapshot = _snapshot! with { Logged = false, QsoStartedAtUtc = null, DraftText = unansweredCq ? _snapshot.DraftText : "" };
            }
            _automation = request.Settings with { MaximumAiHistoryTurns = maximumAiHistory };
            _logOwner = StationQsoLogOwner.TransmittingClient;
            _automaticTransmitAttempts = 0;
            _snapshot = _snapshot! with
            {
                Mode = request.Mode,
                RunState = StationSessionRunState.Starting,
                Stage = "starting",
                StageStartedAtUtc = clock.GetUtcNow(),
                ErrorCode = null,
                DeadlineUtc = null,
                Automation = _automation,
                AutomaticTransmitAttempts = 0,
                AiRequestsUsed = 0,
                AiRequestsRemaining = aiPolicy is { ConversationStyle: not "formal" } ? aiPolicy.MaximumRequestsPerSession : null,
                AiConversationStyle = aiPolicy?.ConversationStyle
            };
            ApplyAssistant();
            // Сначала сохраняем намерение. Ошибка диска не может превратиться в передачу.
            await PersistAsync(token).ConfigureAwait(false);
            OperatorLeaseResponse stationLease = transmissions.TransferToAutomation(lease);
            arm.Disarm();
            _engineCancellation = new CancellationTokenSource();
            _control = new RobotSessionControl();
            IDisposable registration = cancellation.Register(_engineCancellation, stopGeneration);
            CancellationTokenSource engineCancellation = _engineCancellation;
            RobotSessionControl control = _control;
            AiConversationProviderHandle? ownedProvider = provider;
            provider = null;
            QsoAssistantSnapshot? continuing = _assistant?.ExportState();
            StationSessionSnapshot initial = Current();
            _engine = Task.Run(() => RunEngineAsync(stationLease.LeaseToken, origin, initial, continuing,
                ownedProvider, disclosure, aiPolicy, control, engineCancellation, registration), CancellationToken.None);
            runtime.SetRunMode(request.Mode, leases.GetSummary());
            return Current();
        }
        catch
        {
            if (_snapshot?.RunState == StationSessionRunState.Starting && !AutomationActive && !_blocked)
            {
                _snapshot = _snapshot with { RunState = StationSessionRunState.Paused, Stage = "start_rejected" };
                try { await PersistAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (InvalidOperationException) { }
            }
            throw;
        }
        finally { provider?.Dispose(); _gate.Release(); }
    }

    public async Task<StationSessionSnapshot> PauseAsync(PauseStationSessionRequest request, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            if (_engine is not { IsCompleted: false }) return Current();
            if (request.AfterCurrentQso)
            {
                _control!.RequestStopAfterCurrentQso();
                _activeWindowControl?.RequestStopAfterCurrentQso();
            }
            else
            {
                _control!.RequestHandoff();
                _activeWindowControl?.RequestHandoff();
            }
            _snapshot = _snapshot! with
            {
                RunState = StationSessionRunState.Pausing,
                Stage = request.AfterCurrentQso ? "stopping_after_qso" : "pausing_after_tx"
            };
            await PersistAsync(token).ConfigureAwait(false);
            return Current();
        }
        finally { _gate.Release(); }
    }

    public async Task<StationSessionSnapshot> RecoverAsync(string lease, RecoverStationSessionRequest request, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            if (!leases.IsOwner(lease)) throw new UnauthorizedAccessException();
            if (_snapshot!.Revision != request.ExpectedRevision) throw new StationSessionConflictException();
            if (!_blocked || _snapshot.ErrorCode == "station_settings_unavailable")
                throw new InvalidOperationException("Восстановление доступно только для повреждённой сессии. Настройки станции сохраняются отдельно.");
            if (AutomationActive) throw new InvalidOperationException("Дождитесь завершения остановки автомата.");
            ActiveAgentStationProfile station = await profiles.GetActiveAsync(token).ConfigureAwait(false);
            if (station.Id != _snapshot.StationProfileId) throw new StationSessionConflictException();
            StandardQsoAssistant? assistant = station.Operator is null ? null : new(station.Operator, requireTurnEnd: true);
            StationSessionSnapshot replacement = new(station.Id, checked(_snapshot.Revision + 1), AgentRunMode.Manual,
                StationSessionRunState.Paused, assistant?.Phase.ToString() ?? "profile_required", "paused", null, "",
                null, null, null, null, false, Array.Empty<StationSessionExchange>(), Array.Empty<StationSessionExpectation>());
            StationSessionDocument saved = await store.RecoverAsync(new(StationSessionDocument.CurrentVersion,
                replacement, assistant?.ExportState(), null), paths.MachineDiagnosticsDirectory, token).ConfigureAwait(false);
            _snapshot = saved.Snapshot;
            _assistant = assistant;
            ClearContact(true);
            _operator = station.Operator;
            _automation = null;
            _logOwner = StationQsoLogOwner.StationAssistant;
            _blocked = false;
            ApplyAssistant();
            events.Publish(AgentEventType.StatusChanged, "Сессия восстановлена. Исходный файл сохранён в приватной диагностике.",
                runtime.GetSnapshot(leases.GetSummary()).Revision, code: "session.changed");
            return Current();
        }
        finally { _gate.Release(); }
    }

    public Task RecordTransmitIntentAsync(SendCwRequest request, CancellationToken token) =>
        RecordTransmitIntentCoreAsync(request.Text, request.FrequencyHz, request, token);

    public Task RecordTransmitIntentAsync(string text, long frequencyHz, CancellationToken token) =>
        RecordTransmitIntentCoreAsync(text, frequencyHz, null, token);

    private async Task RecordTransmitIntentCoreAsync(string text, long frequencyHz, SendCwRequest? transmission, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            EnsureWritable();
            if (transmission is not null)
            {
                if (AutomationActive && transmission.Confirmation == AgentProtocol.QsoRobotCwConfirmation)
                {
                    if (_automaticTransmitAttempts >= _automation!.MaximumTotalTransmissions)
                        throw new InvalidOperationException("Достигнут общий лимит автоматических передач этой сессии.");
                    _automaticTransmitAttempts++;
                    _snapshot = _snapshot! with { AutomaticTransmitAttempts = _automaticTransmitAttempts };
                }
                _automation = (_automation ?? new(frequencyHz)) with
                {
                    FrequencyHz = frequencyHz,
                    WordsPerMinute = transmission.WordsPerMinute,
                    RfPowerLevel = transmission.RfPowerLevel,
                    HumanizedTiming = transmission.HumanizedTiming,
                    TimingSeed = transmission.TimingSeed
                };
                // Старый клиент сам пишет ADIF. Новый ручной клиент явно передаёт владение серверу;
                // robot runner всегда завершает свою запись сам, независимо от места его запуска.
                _logOwner = transmission.Confirmation == AgentProtocol.QsoRobotCwConfirmation || !transmission.StationOwnsQsoLogging
                    ? StationQsoLogOwner.TransmittingClient : StationQsoLogOwner.StationAssistant;
            }
            _snapshot = _snapshot! with
            {
                DraftText = text,
                Stage = "transmitting",
                StageStartedAtUtc = clock.GetUtcNow(),
                TransmitText = text,
                TransmitStartedAtUtc = null,
                History = AddHistory(new(NextSequence(), clock.GetUtcNow(), false, text, false, frequencyHz))
            };
            await PersistAsync(token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task RecordTransmittedAsync(string text, long frequencyHz, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            EnsureWritable();
            string? editedDuringTransmit = _snapshot!.TransmitText == text && _snapshot.DraftText != text ? _snapshot.DraftText : null;
            StationSessionExchange[] history = _snapshot!.History.ToArray();
            int index = Array.FindLastIndex(history, item => !item.IsReceived && !item.Confirmed && item.Text == text && item.FrequencyHz == frequencyHz);
            if (index >= 0) history[index] = history[index] with { Confirmed = true };
            else history = AddHistory(new(NextSequence(), clock.GetUtcNow(), false, text, true, frequencyHz)).ToArray();
            _snapshot = _snapshot with
            {
                History = Array.AsReadOnly(history),
                Stage = "awaiting_reply",
                StageStartedAtUtc = clock.GetUtcNow(),
                TransmitText = null,
                TransmitStartedAtUtc = null,
                StageDetail = "Передача завершена, возврат в приём подтверждён. Ожидаем ответ корреспондента."
            };
            if (IsQsoEngine)
            {
                _qsoFrequency = frequencyHz;
                _lastContact = clock.GetUtcNow();
            }
            else
            {
                bool formalStepConfirmed;
                bool ownCq = CqMessageParser.TryGetCallingStation(text, out string? call) && call == _operator?.Callsign;
                if (_assistant?.PendingSuggestion is { } pending && _assistant.MatchesPendingPurpose(text) &&
                    (_qsoFrequency is null || _qsoFrequency == frequencyHz || ownCq))
                {
                    _assistant.ConfirmSent(pending, text);
                    formalStepConfirmed = true;
                }
                else formalStepConfirmed = _assistant?.TryRegisterTransmittedCq(text) == true;
                if (formalStepConfirmed)
                {
                    if (ownCq) ClearContact();
                    _qsoFrequency = frequencyHz;
                    _lastContact = clock.GetUtcNow();
                    _canUseShortReply = _qsoTone is not null;
                    DateTimeOffset started = index >= 0 ? history[index].TimestampUtc : clock.GetUtcNow();
                    _snapshot = _snapshot with
                    {
                        QsoStartedAtUtc = ownCq ? started : _snapshot.QsoStartedAtUtc ?? started,
                        Logged = false
                    };
                }
                else _canUseShortReply = false;
                ApplyAssistant();
                if (!formalStepConfirmed && !AutomationActive)
                    _snapshot = _snapshot with
                    {
                        DraftText = text,
                        Stage = "manual_text_sent",
                        StageDetail = "Текст передан, возврат в приём подтверждён. Формальный шаг QSO не изменён; можно подготовить следующий ответ."
                    };
                await LogCompletedAsync(frequencyHz, token).ConfigureAwait(false);
            }
            if (editedDuringTransmit is not null)
                _snapshot = _snapshot with { DraftText = editedDuringTransmit };
            await PersistAsync(token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Kestrel завершает долгие HTTP-запросы до StopAsync остальных hosted services.
        // Отмена внутреннего SSE на этой ранней границе не даёт shutdown ждать собственный клиент.
        using CancellationTokenRegistration hostStopping = lifetime.ApplicationStopping.Register(() =>
        {
            _ready = false;
            cancellation.Cancel();
        });
        await GetSnapshotAsync(stoppingToken).ConfigureAwait(false);
        _ready = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await foreach (AgentEvent item in events.SubscribeSessionEvents(() =>
                {
                    _blocked = true;
                    cancellation.Cancel();
                }, stoppingToken).ConfigureAwait(false))
                {
                    try { await ProcessEventAsync(item, stoppingToken).ConfigureAwait(false); }
                    catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                    {
                        // Повреждённая сессия остаётся видимой; следующий TX блокируется до восстановления данных.
                        cancellation.Cancel();
                    }
                }
            }
            catch (IOException)
            {
                await _gate.WaitAsync(stoppingToken).ConfigureAwait(false);
                try
                {
                    _blocked = true;
                    _snapshot = _snapshot! with
                    {
                        RunState = StationSessionRunState.Faulted,
                        Stage = "session_event_overflow",
                        ErrorCode = "session_event_overflow"
                    };
                }
                finally { _gate.Release(); }
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _ready = false;
        cancellation.Cancel();
        if (_engine is { } engine)
            await engine.WaitAsync(cancellationToken).ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ProcessEventAsync(AgentEvent item, CancellationToken token)
    {
        if (item.Type == AgentEventType.CwDecoded && (item.DecodedCw is not { Confidence: >= 0.65 and <= 1 } decoded || !double.IsFinite(decoded.ToneFrequencyHz) ||
            string.IsNullOrWhiteSpace(decoded.Text) || decoded.Text.Length > StationSessionStore.MaximumTextLength)) return;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            if (_blocked) return;
            if (item.Code == CwReceiveGuard.BoundaryCode) { BreakReception(); return; }
            if (item.Type == AgentEventType.StopRequested) BreakReception();
            if (item.Type == AgentEventType.StopRequested && item.TimestampUtc < _snapshot!.StageStartedAtUtc) return;
            if (item.Type == AgentEventType.CwDecoded && item.DecodedCw is { } received)
            {
                _snapshot = _snapshot! with
                {
                    History = AddHistory(new(NextSequence(), item.TimestampUtc, true,
                    received.Text, true, received.RadioFrequencyHz ?? 0))
                };
                long seq = _snapshot.History[^1].Sequence;
                _tones[seq] = received.ToneFrequencyHz;
                if (!SameSignal(received.RadioFrequencyHz ?? 0, received.ToneFrequencyHz)) _canUseShortReply = false;
                _tones.Remove(seq - StationSessionStore.MaximumHistoryEntries);
                if (IsQsoEngine && received.RadioFrequencyHz == _automation?.FrequencyHz &&
                    _assistant?.RemoteCallsign is { } currentCall && _operator is not null &&
                    StationAiContext.BelongsToConversation(received.Text, _operator.Callsign, currentCall))
                {
                    _qsoFrequency = received.RadioFrequencyHz;
                    _qsoTone = received.ToneFrequencyHz;
                    _lastContact = item.TimestampUtc;
                }
                bool aiOwnsSelection = AutomationActive && _snapshot.Mode == AgentRunMode.AiRobot;
                string receivedTurn = AssembleReceivedTurn(_snapshot.History);
                if (!IsQsoEngine && _assistant is not null &&
                    SameSignal(received.RadioFrequencyHz ?? 0, received.ToneFrequencyHz) && (!aiOwnsSelection ||
                    _snapshot.RemoteCallsign is { } aiRemote && CqMessageParser.ContainsCallsign(receivedTurn, aiRemote)))
                {
                    QsoSuggestion? previousSuggestion = _assistant.PendingSuggestion;
                    bool canShorten = _canUseShortReply && FreshContact() && _qsoTone is not null;
                    if (_assistant.PendingSuggestion is null &&
                        _assistant.ProcessReceived(receivedTurn, canShorten) is not null)
                    {
                        if (_assistant.PendingSuggestion?.Kind == QsoSuggestionKind.AnswerCq)
                            _manualOnlyCall = !CqMessageParser.IsOpenCq(receivedTurn);
                        _qsoFrequency = received.RadioFrequencyHz ?? 0;
                        _qsoTone = received.ToneFrequencyHz;
                        _lastContact = item.TimestampUtc;
                        _canUseShortReply = false;
                    }
                    else if (StandardQsoAssistant.HasTurnEnd(receivedTurn)) _canUseShortReply = false;
                    ApplyAssistant(updateDraft: _snapshot.Mode == AgentRunMode.SemiAutomatic && _snapshot.TransmitText is null &&
                        previousSuggestion != _assistant.PendingSuggestion);
                    if (_assistant.Phase != QsoPhase.Listening)
                        _snapshot = _snapshot with { QsoStartedAtUtc = _snapshot.QsoStartedAtUtc ?? item.TimestampUtc };
                    await LogCompletedAsync(received.RadioFrequencyHz ?? 0, token).ConfigureAwait(false);
                }
            }
            else if (item.Type == AgentEventType.CwTransmitStarted)
            {
                if (_snapshot!.TransmitText is null || item.TimestampUtc < _snapshot.StageStartedAtUtc) return;
                _snapshot = _snapshot with { TransmitStartedAtUtc = item.TimestampUtc };
            }
            else if (item.Type == AgentEventType.QsoLogged)
            {
                if (item.LoggedQso?.Callsign != _snapshot!.RemoteCallsign) return;
                _snapshot = _snapshot with { Logged = true };
            }
            else if (_engine is not { IsCompleted: false })
            {
                bool unsafeRadio = runtime.GetSnapshot(leases.GetSummary()).Radio.IsTransmitting;
                _snapshot = _snapshot! with
                {
                    RunState = unsafeRadio ? StationSessionRunState.Faulted : StationSessionRunState.Paused,
                    Stage = unsafeRadio ? "safe_rx_unconfirmed" : "stopped",
                    ErrorCode = unsafeRadio ? "safe_rx_unconfirmed" : null,
                    DeadlineUtc = null,
                    TransmitText = unsafeRadio ? _snapshot.TransmitText : null,
                    TransmitStartedAtUtc = unsafeRadio ? _snapshot.TransmitStartedAtUtc : null
                };
            }
            else return;
            await PersistAsync(token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task EnsureLoadedAsync(CancellationToken token)
    {
        ActiveAgentStationProfile station;
        try { station = await profiles.GetActiveAsync(token).ConfigureAwait(false); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            _blocked = true;
            cancellation.Cancel();
            _snapshot ??= new("unavailable", 0, AgentRunMode.Manual, StationSessionRunState.Faulted,
                "profile_required", "station_settings_unavailable", null, "", null, null, null, null,
                false, Array.Empty<StationSessionExchange>(), Array.Empty<StationSessionExpectation>());
            _snapshot = _snapshot with
            {
                RunState = StationSessionRunState.Faulted,
                Stage = "station_settings_unavailable",
                ErrorCode = "station_settings_unavailable"
            };
            return;
        }
        if (_snapshot?.StationProfileId == station.Id)
        {
            if (_operator != station.Operator && AutomationActive)
            {
                cancellation.Cancel();
                throw new InvalidOperationException("Профиль оператора изменился. Автомат остановлен; подтвердите его запуск заново.");
            }
            if (_operator != station.Operator && _engine is not { IsCompleted: false })
            {
                _operator = station.Operator;
                ClearContact(true);
                _logOwner = StationQsoLogOwner.StationAssistant;
                _assistant = _operator is null ? null : new(_operator, allowDirectedStart: true, requireTurnEnd: true);
                _snapshot = _snapshot with
                {
                    DraftText = "",
                    QsoStartedAtUtc = null,
                    Logged = false,
                    History = Array.Empty<StationSessionExchange>(),
                    Expectations = Array.Empty<StationSessionExpectation>()
                };
                ApplyAssistant();
                if (!_blocked) await PersistAsync(token).ConfigureAwait(false);
            }
            return;
        }
        if (_engine is { IsCompleted: false }) throw new InvalidOperationException("Сначала остановите автомат текущей станции.");
        _operator = station.Operator;
        ClearContact(true);
        _assistant = _operator is null ? null : new(_operator, allowDirectedStart: true, requireTurnEnd: true);
        _automation = null;
        _logOwner = StationQsoLogOwner.StationAssistant;
        _blocked = false;
        _snapshot = new(station.Id, 0, AgentRunMode.Manual, StationSessionRunState.Idle,
            _operator is null ? "profile_required" : QsoPhase.Listening.ToString(), "listening", null, "", null, null,
            null, null, false, Array.Empty<StationSessionExchange>(), Array.Empty<StationSessionExpectation>());
        try
        {
            StationSessionDocument? saved = await store.LoadAsync(station.Id, token).ConfigureAwait(false);
            if (saved is null)
            {
                string imported = Path.Combine(paths.MachineSettingsDirectory, "imported-automation", station.Id + ".json");
                if (File.Exists(imported))
                {
                    await using FileStream input = new(imported, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (input.Length > 64 * 1024) throw new InvalidDataException("Параметры импортированного профиля повреждены.");
                    _automation = await System.Text.Json.JsonSerializer.DeserializeAsync<StationAutomationSettings>(input,
                        ImportedSettingsJson, token).ConfigureAwait(false)
                        ?? throw new InvalidDataException("Параметры импортированного профиля пусты.");
                    StationSessionStore.ValidateAutomation(_automation);
                    // Импорт содержит только параметры: режим остаётся ручным, передача не разрешается.
                    await PersistAsync(token).ConfigureAwait(false);
                }
                return;
            }
            _snapshot = saved.Snapshot;
            BreakReception();
            _automation = saved.Automation;
            _logOwner = saved.LogOwner;
            _automaticTransmitAttempts = saved.Snapshot.AutomaticTransmitAttempts;
            if (saved.Qso is { } qso)
            {
                if (_operator is null || _operator != qso.Operator)
                {
                    _snapshot = _snapshot with
                    {
                        RunState = StationSessionRunState.Paused,
                        DraftText = "",
                        QsoStartedAtUtc = null,
                        Logged = false,
                        ErrorCode = "operator_profile_changed",
                        History = Array.Empty<StationSessionExchange>(),
                        Expectations = Array.Empty<StationSessionExpectation>()
                    };
                    ApplyAssistant();
                    await PersistAsync(token).ConfigureAwait(false);
                }
                else
                {
                    _assistant = StandardQsoAssistant.RestoreState(_operator, qso);
                    if (qso.Phase is not (QsoPhase.Listening or QsoPhase.Completed))
                        _qsoFrequency = _snapshot.History.LastOrDefault(item => item.Confirmed)?.FrequencyHz;
                }
            }
            else if (_operator is not null && _snapshot.History.Count > 0)
            {
                _snapshot = _snapshot with
                {
                    History = Array.Empty<StationSessionExchange>(),
                    DraftText = "",
                    Logged = false,
                    QsoStartedAtUtc = null,
                    ErrorCode = "operator_profile_changed"
                };
                ApplyAssistant();
                await PersistAsync(token).ConfigureAwait(false);
            }
            if (_snapshot.RunState is StationSessionRunState.Starting or StationSessionRunState.Running or StationSessionRunState.Pausing)
            {
                _snapshot = _snapshot with
                {
                    RunState = StationSessionRunState.Paused,
                    Stage = "paused",
                    DeadlineUtc = null,
                    TransmitText = null,
                    TransmitStartedAtUtc = null,
                    ErrorCode = "restart_requires_confirmation"
                };
                await PersistAsync(token).ConfigureAwait(false);
            }
            else if (_snapshot.TransmitText is not null || _snapshot.TransmitStartedAtUtc is not null)
            {
                _snapshot = _snapshot with
                {
                    RunState = StationSessionRunState.Paused,
                    Stage = "paused",
                    DeadlineUtc = null,
                    TransmitText = null,
                    TransmitStartedAtUtc = null,
                    ErrorCode = "restart_transmission_unconfirmed"
                };
                await PersistAsync(token).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            _blocked = true;
            _snapshot = _snapshot with
            {
                RunState = StationSessionRunState.Faulted,
                Stage = "session_unavailable",
                ErrorCode = "session_file_invalid",
                DeadlineUtc = null
            };
        }
    }

    private async Task PersistAsync(CancellationToken token)
    {
        EnsureWritable();
        StationSessionSnapshot next = _snapshot! with
        {
            Revision = _snapshot!.Revision + 1,
            Automation = _automation,
            ServerTimeUtc = default
        };
        try
        {
            await store.SaveAsync(new(StationSessionDocument.CurrentVersion, next, _assistant?.ExportState(), _automation, _logOwner), token)
                .ConfigureAwait(false);
            _snapshot = next;
            events.Publish(AgentEventType.StatusChanged, "Состояние сессии станции обновлено.",
                runtime.GetSnapshot(leases.GetSummary()).Revision, code: "session.changed");
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _blocked = true;
            _snapshot = next with { RunState = StationSessionRunState.Faulted, Stage = "session_unavailable", ErrorCode = "session_save_failed" };
            cancellation.Cancel();
            throw new InvalidOperationException("Сессия станции не сохранена. Передача заблокирована; проверьте доступ к диску.");
        }
    }

    public async Task RecordTransmissionInterruptedAsync()
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_blocked || _snapshot is null) return;
            bool unsafeRadio = runtime.GetSnapshot(leases.GetSummary()).Radio.IsTransmitting;
            _snapshot = _snapshot with
            {
                Stage = unsafeRadio ? "safe_rx_unconfirmed" : "transmission_interrupted",
                ErrorCode = unsafeRadio ? "safe_rx_unconfirmed" : "transmission_interrupted",
                RunState = unsafeRadio ? StationSessionRunState.Faulted : StationSessionRunState.Paused,
                DeadlineUtc = null,
                TransmitText = unsafeRadio ? _snapshot.TransmitText : null,
                TransmitStartedAtUtc = unsafeRadio ? _snapshot.TransmitStartedAtUtc : null
            };
            try { await PersistAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (InvalidOperationException) { }
        }
        finally { _gate.Release(); }
    }

    private void EnsureWritable()
    {
        if (_blocked) throw new InvalidOperationException("Сохранённая сессия недоступна. Исходный файл сохранён; автомат заблокирован.");
    }

    private void EnsureEditable(string lease, long revision)
    {
        EnsureWritable();
        if (!leases.IsOwner(lease)) throw new UnauthorizedAccessException();
        if (_snapshot!.Revision != revision) throw new StationSessionConflictException();
        if (_engine is { IsCompleted: false }) throw new InvalidOperationException("Сначала поставьте автомат станции на паузу.");
    }

    private bool IsQsoEngine => _engine is { IsCompleted: false } &&
        (_snapshot?.Mode == AgentRunMode.QsoRobot || _snapshot is { Mode: AgentRunMode.AiRobot, AiConversationStyle: "formal" });
    private StationSessionSnapshot Current() => _snapshot! with
    {
        ServerTimeUtc = clock.GetUtcNow(),
        Automation = _automation,
        History = Array.AsReadOnly(_snapshot!.History.ToArray()),
        Expectations = Array.AsReadOnly(_snapshot.Expectations.ToArray()),
        Decisions = Array.AsReadOnly((_snapshot.Decisions ?? []).ToArray())
    };
    private long NextSequence() => _snapshot!.History.Count == 0 ? 1 : _snapshot.History[^1].Sequence + 1;
    private System.Collections.ObjectModel.ReadOnlyCollection<StationSessionExchange> AddHistory(StationSessionExchange exchange) =>
        Array.AsReadOnly(_snapshot!.History.Append(exchange).TakeLast(StationSessionStore.MaximumHistoryEntries).ToArray());

    private string AssembleReceivedTurn(IReadOnlyList<StationSessionExchange> history, long? sequence = null)
    {
        int index = history.Count - 1;
        if (sequence is not null)
            while (index >= 0 && history[index].Sequence != sequence) index--;
        if (index < 0 || !history[index].IsReceived) return "";
        long frequency = history[index].FrequencyHz;
        string text = history[index].Text;
        for (int i = index - 1; i >= 0; i--)
        {
            StationSessionExchange previous = history[i];
            if (previous.Sequence <= _receptionBoundary || !_tones.TryGetValue(previous.Sequence, out double tone) ||
                !_tones.TryGetValue(history[index].Sequence, out double target) || Math.Abs(target - tone) > CwReceiveGuard.ToneToleranceHz ||
                !CwReceiveGuard.IsRecent(history[i + 1].TimestampUtc, previous.TimestampUtc, CwReceiveGuard.FragmentGap) ||
                !previous.IsReceived || previous.FrequencyHz != frequency || StandardQsoAssistant.HasTurnEnd(previous.Text) ||
                previous.Text.Length + text.Length + 1 > 600) break;
            text = previous.Text + " " + text;
        }
        return text;
    }

    private void ApplyAssistant(bool updateDraft = true)
    {
        if (_assistant is null)
        {
            _snapshot = _snapshot! with
            {
                Phase = "profile_required",
                RemoteCallsign = null,
                ReceivedRst = null,
                SentRst = null,
                Expectations = Array.Empty<StationSessionExpectation>()
            };
            return;
        }
        _snapshot = _snapshot! with
        {
            Phase = _assistant.Phase.ToString(),
            RemoteCallsign = _assistant.RemoteCallsign,
            ReceivedRst = _assistant.ReceivedRst,
            SentRst = _assistant.SentRst,
            Expectations = Array.AsReadOnly(_assistant.PreviewRemainingTransmissions(_automation?.InitiateCq == true)
                .Select(static item => new StationSessionExpectation(item.IsReceived, item.Text)).ToArray())
        };
        if (updateDraft && _assistant.PendingSuggestion is { } suggestion)
            _snapshot = _snapshot with { DraftText = suggestion.Text };
    }

    private async Task LogCompletedAsync(long frequencyHz, CancellationToken token)
    {
        if (_logOwner != StationQsoLogOwner.StationAssistant || AutomationActive || _snapshot!.Logged || _assistant?.Phase != QsoPhase.Completed || _assistant.RemoteCallsign is null ||
            _operator is null || frequencyHz <= 0 || _qsoFrequency != frequencyHz || _snapshot.QsoStartedAtUtc is not { } started) return;
        QsoLogEntry entry = new(started, _assistant.RemoteCallsign, new(frequencyHz), _assistant.SentRst, _assistant.ReceivedRst);
        await logbook.AppendAsync(entry, _operator.Callsign, token).ConfigureAwait(false);
        _snapshot = _snapshot with { Logged = true, RunState = StationSessionRunState.Completed, Stage = "completed" };
        events.Publish(AgentEventType.QsoLogged, "QSO записано в журнал станции.", runtime.GetSnapshot(leases.GetSummary()).Revision,
            loggedQso: new(started, entry.Callsign, frequencyHz / 1_000_000m, "CW", entry.RstSent, entry.RstReceived));
    }

    private Uri GetBoundOrigin()
    {
        string[] addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses.ToArray() ?? [];
        Uri? address = addresses.Select(static value => Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ? uri : null)
            .Where(static uri => uri?.Scheme == "http" && uri.Port > 0).OrderByDescending(static uri => uri!.IsLoopback).FirstOrDefault();
        if (address is null) throw new InvalidOperationException("Сервер станции ещё запускается.");
        UriBuilder origin = new(address);
        if (address.Host is "0.0.0.0" or "[::]" or "::" or "*") origin.Host = "127.0.0.1";
        return origin.Uri;
    }

    public override void Dispose()
    {
        cancellation.Cancel();
        base.Dispose();
        _gate.Dispose();
    }
}
