using System.ComponentModel;
using System.Text.Json;
using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Domain.Transmission;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;
using CWCopilot.Radio.Xiegu.X6100;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Agent;

public sealed class Icom7100AgentRadioSession(
    AgentStationProfileStore stationStore,
    IIcom7100SessionTransportFactory transportFactory,
    AgentRuntimeState runtimeState,
    OperatorLeaseManager leaseManager,
    AgentEventHub eventHub,
    TimeProvider timeProvider,
    ILogger<Icom7100AgentRadioSession> logger,
    AgentTxSafetyStore? safetyStore = null,
    ICwAudioOutput? cwAudioOutput = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ICivTransport? _transport;
    private Icom7100ReceiveController? _controller;
    private X6100ReceiveController? _x6100Controller;
    private IStationCwTransmitter? _cwKeyer;
    private Icom7100Settings? _settings;
    private Icom7100ReceiveState? _initialState;
    private X6100ReceiveState? _x6100InitialState;
    private string _radioModelId = AgentStationProfileStore.Icom7100ModelId;
    private string _radioModelName = "Icom IC-7100";
    private bool _receiverWasConfigured;
    private volatile bool _safeRxUnconfirmed = safetyStore?.RequiresRecovery ?? false;
    private bool _disposed;
    private int _stopGeneration;
    private int _stopping;
    private readonly Lock _sendSync = new();
    private CancellationTokenSource? _pendingSend;
    private bool _shutdownRequested;

    public bool IsConnected => _controller is not null || _x6100Controller is not null;
    public bool SafeRxUnconfirmed => _safeRxUnconfirmed;

    public bool TryBeginShutdown()
    {
        // Нельзя завершать сервер посреди CAT preflight, настройки, STOP или восстановления.
        if (!_gate.Wait(0)) return false;
        try
        {
            lock (_sendSync)
            {
                if (_disposed || _shutdownRequested || _pendingSend is not null || _stopping != 0 || _safeRxUnconfirmed) return false;
                AgentStatusResponse snapshot = runtimeState.GetSnapshot(leaseManager.GetSummary());
                if (snapshot.Radio.IsTransmitting || snapshot.Activity is AgentActivity.Transmitting or AgentActivity.Stopping or AgentActivity.Faulted)
                    return false;
                _shutdownRequested = true;
                return true;
            }
        }
        finally { _gate.Release(); }
    }

    private void EnsureNotShuttingDown()
    {
        if (_shutdownRequested) throw new InvalidOperationException("Станция завершает работу для обновления. Новые команды не принимаются.");
    }

    public async Task<AgentStatusResponse> ConnectAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureNotShuttingDown();
            if (IsConnected)
            {
                return await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
            }

            Icom7100Settings? settings;
            try
            {
                ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken)
                    .ConfigureAwait(false);
                _radioModelId = station.RadioModelId;
                _radioModelName = station.RadioModelName;
                settings = station.Hardware;
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                return UpdateFault(exception);
            }
            if (settings is null || string.IsNullOrWhiteSpace(settings.PortName))
            {
                return UpdateRadio(
                    new AgentRadioStatus(
                        _radioModelName,
                        AgentDeviceConnectionState.NotConfigured,
                        FrequencyHz: null,
                        Mode: null,
                        IsTransmitting: false,
                        TransmitInterlockEnabled: true,
                        LastError: "The local hardware profile is not configured."),
                    AgentEventType.Warning,
                    "Radio connection is unavailable because the local profile is not configured.");
            }

            _settings = settings;
            UpdateRadio(
                new AgentRadioStatus(
                    _radioModelName,
                    AgentDeviceConnectionState.Connecting,
                    FrequencyHz: null,
                    Mode: null,
                    IsTransmitting: false,
                    TransmitInterlockEnabled: true,
                    LastError: null),
                AgentEventType.StatusChanged,
                $"The Agent is connecting to {_radioModelName}.");

            ICivTransport? transport = null;
            try
            {
                transport = transportFactory.Create(settings);
                await transport.OpenAsync(cancellationToken).ConfigureAwait(false);
                _transport = transport;
                AgentStatusResponse status;
                if (_radioModelId.Equals(
                        AgentStationProfileStore.XieguX6100ModelId,
                        StringComparison.OrdinalIgnoreCase))
                {
                    X6100ReceiveController controller = new(transport);
                    await controller.VerifyIdentityAsync(cancellationToken).ConfigureAwait(false);
                    X6100ReceiveState state = await controller.ReadStateAsync(cancellationToken)
                        .ConfigureAwait(false);
                    _x6100Controller = controller;
                    _x6100InitialState = state;
                    if (cwAudioOutput is not null && !string.IsNullOrWhiteSpace(settings.CwAudioOutputId))
                        _cwKeyer = new X6100UsbCwTransmitter(transport, cwAudioOutput, settings.CwAudioOutputId,
                            settings.CwAudioOutputLevelPercent, PublishTransmitStarted);
                    if (await controller.ReadIsTransmittingAsync(cancellationToken).ConfigureAwait(false))
                        MarkReceiveUnconfirmed();
                    else ConfirmReceive();
                    status = UpdateConnectedState(state);
                }
                else
                {
                    Icom7100ReceiveController controller = new(transport);
                    Icom7100ReceiveState state = await controller.ReadStateAsync(cancellationToken)
                        .ConfigureAwait(false);
                    _controller = controller;
                    _cwKeyer = new Icom7100CwKeyer(
                        transport,
                        timeProvider,
                        transportIsAlreadyOpen: true,
                        leaveTransportOpen: true,
                        transmissionStarted: PublishTransmitStarted,
                        meterUpdated: runtimeState.RecordTxMeter);
                    _initialState = state;
                    // Читаем реальный TX и при первом подключении: прошлый процесс мог аварийно завершиться.
                    {
                        Icom7100CwController safetyController = new(transport);
                        bool isTransmitting = await safetyController
                            .ReadIsTransmittingAsync(cancellationToken)
                            .ConfigureAwait(false);
                        if (isTransmitting)
                        {
                            MarkReceiveUnconfirmed();
                            return UpdateRadio(
                                new AgentRadioStatus(
                                    _radioModelName,
                                    AgentDeviceConnectionState.Faulted,
                                    state.Frequency.Hertz,
                                    state.Mode.Mode.ToString(),
                                    IsTransmitting: true,
                                    TransmitInterlockEnabled: true,
                                    LastError: "The radio still reports TX. Use STOP; safe RX is not confirmed."),
                                AgentEventType.Error,
                                "The radio reconnected, but safe RX is not confirmed.");
                        }
                        ConfirmReceive();
                    }
                    status = await UpdateIcomStateAsync(state, cancellationToken).ConfigureAwait(false);
                }
                AgentLogMessages.RadioConnected(
                    logger,
                    status.Radio.FrequencyHz,
                    status.Radio.Mode);
                return status;
            }
            catch (OperationCanceledException)
            {
                if (_transport is not null) await DisposeTransportAsync().ConfigureAwait(false);
                else if (transport is not null) await transport.DisposeAsync().ConfigureAwait(false);

                throw;
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                if (_transport is not null) await DisposeTransportAsync().ConfigureAwait(false);
                else if (transport is not null) await transport.DisposeAsync().ConfigureAwait(false);

                return UpdateFault(exception);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStatusResponse> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureNotShuttingDown();
            return await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStatusResponse> ConfigureReceiveAsync(
        ConfigureReceiveRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RadioFrequency frequency = new(request.FrequencyHz);
        RadioMode mode = ToRadioMode(request.Mode);
        if (request.Filter is < 1 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Filter must be 1, 2, or 3.");
        }

        if (request.SquelchLevel is < 0 or > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Squelch must be 0 to 255.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureNotShuttingDown();
            EnsureReceiveConfirmed();
            if (!IsConnected)
            {
                return UpdateRadio(
                    new AgentRadioStatus(
                        _radioModelName,
                        AgentDeviceConnectionState.Disconnected,
                        FrequencyHz: null,
                        Mode: null,
                        IsTransmitting: false,
                        TransmitInterlockEnabled: true,
                        LastError: "Connect the radio to the Agent first."),
                    AgentEventType.Warning,
                    "Receiver configuration was rejected because the CAT session is disconnected.");
            }

            if (_x6100Controller is not null)
            {
                X6100Capabilities.EnsureReceiveFrequencySupported(frequency);
                X6100Capabilities.EnsureModeSupported(mode);
            }
            // Внешняя PTT могла включиться после последнего опроса состояния.
            await RequirePhysicalReceiveAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                _receiverWasConfigured = true;
                AgentStatusResponse status;
                long configuredFrequency;
                int configuredSquelch;
                RadioMode configuredMode;
                if (_x6100Controller is not null)
                {
                    await _x6100Controller.SetFrequencyAsync(frequency, cancellationToken)
                        .ConfigureAwait(false);
                    await _x6100Controller.SetModeAsync(mode, request.Filter, cancellationToken)
                        .ConfigureAwait(false);
                    await _x6100Controller.SetSquelchAsync(request.SquelchLevel, cancellationToken)
                        .ConfigureAwait(false);
                    X6100ReceiveState state = await _x6100Controller
                        .ReadStateAsync(cancellationToken)
                        .ConfigureAwait(false);
                    if (state.Frequency != frequency || state.Mode != mode || state.Filter != request.Filter ||
                        state.SquelchLevel != request.SquelchLevel)
                        throw new InvalidOperationException("X6100 не подтвердил выбранную частоту, режим или SQL.");
                    status = UpdateConnectedState(state);
                    configuredFrequency = state.Frequency.Hertz;
                    configuredMode = state.Mode;
                    configuredSquelch = state.SquelchLevel;
                }
                else
                {
                    await _controller!.SetFrequencyAsync(frequency, cancellationToken)
                        .ConfigureAwait(false);
                    await _controller.SetModeAsync(mode, request.Filter, cancellationToken)
                        .ConfigureAwait(false);
                    await _controller.SetSquelchLevelAsync(request.SquelchLevel, cancellationToken)
                        .ConfigureAwait(false);
                    Icom7100ReceiveState state = await _controller
                        .ReadStateAsync(cancellationToken)
                        .ConfigureAwait(false);
                    if (state.Frequency != frequency || state.Mode.Mode != mode || state.Mode.Filter != request.Filter ||
                        state.SquelchLevel != request.SquelchLevel)
                        throw new InvalidOperationException("IC-7100 не подтвердил выбранную частоту, режим или SQL.");
                    status = await UpdateIcomStateAsync(state, cancellationToken).ConfigureAwait(false);
                    configuredFrequency = state.Frequency.Hertz;
                    configuredMode = state.Mode.Mode;
                    configuredSquelch = state.SquelchLevel;
                }
                AgentLogMessages.ReceiverConfigured(
                    logger,
                    configuredFrequency,
                    configuredMode,
                    configuredSquelch);
                return status;
            }
            catch (OperationCanceledException)
            {
                await TryRestoreInitialStateAsync(CancellationToken.None).ConfigureAwait(false);
                await DisposeTransportAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                await TryRestoreInitialStateAsync(CancellationToken.None).ConfigureAwait(false);
                await DisposeTransportAsync().ConfigureAwait(false);
                return UpdateFault(exception);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStatusResponse> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            bool restored = await TryRestoreInitialStateAsync(cancellationToken).ConfigureAwait(false);
            await DisposeTransportAsync().ConfigureAwait(false);
            _initialState = null;
            _x6100InitialState = null;
            _receiverWasConfigured = false;
            if (!restored || _safeRxUnconfirmed)
            {
                AgentLogMessages.ReceiverRestoreFailed(logger);
                return UpdateRadio(
                    new AgentRadioStatus(
                        _radioModelName,
                        AgentDeviceConnectionState.Faulted,
                        FrequencyHz: null,
                        Mode: null,
                        IsTransmitting: _safeRxUnconfirmed,
                        TransmitInterlockEnabled: true,
                        LastError: _safeRxUnconfirmed
                            ? "Safe RX was not confirmed. The radio state is unknown; new TX is blocked."
                            : "The original radio state could not be restored."),
                    AgentEventType.Error,
                    $"{_radioModelName} disconnected, but its original state could not be restored.");
            }

            ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken)
                .ConfigureAwait(false);
            AgentStatusResponse status = UpdateRadio(
                new AgentRadioStatus(
                    station.RadioModelName,
                    string.IsNullOrWhiteSpace(station.Hardware.PortName)
                        ? AgentDeviceConnectionState.NotConfigured
                        : AgentDeviceConnectionState.Disconnected,
                    FrequencyHz: null,
                    Mode: null,
                    IsTransmitting: false,
                    TransmitInterlockEnabled: true,
                    LastError: null),
                AgentEventType.StatusChanged,
                $"{_radioModelName} disconnected from the Agent.");
            AgentLogMessages.RadioDisconnected(logger);
            return status;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RequestStopTransmissionAsync(CancellationToken cancellationToken = default)
    {
        Task cancellationCallbacks;
        lock (_sendSync)
        {
            Interlocked.Increment(ref _stopGeneration);
            Interlocked.Increment(ref _stopping);
            cancellationCallbacks = _pendingSend?.CancelAsync() ?? Task.CompletedTask;
        }
        try
        {
            IStationCwTransmitter? keyer = _cwKeyer;
            if (keyer is not null)
            {
                try
                {
                    MarkReceiveUnconfirmed();
                    await keyer.StopAsync(cancellationToken).ConfigureAwait(false);
                    if (keyer.LastReceiveConfirmed) ConfirmReceive();
                }
                catch (ObjectDisposedException)
                {
                    if (_safeRxUnconfirmed)
                        throw new InvalidOperationException("Safe RX was not confirmed. Reconnect the radio and retry STOP.");
                }
                catch (Exception exception) when (IsRecoverable(exception) || exception is OperationCanceledException)
                {
                    MarkReceiveUnconfirmed();
                    UpdateFault(exception);
                    throw;
                }
            }
            else if (_x6100Controller is not null && _transport is not null)
            {
                if (await _x6100Controller.ReadIsTransmittingAsync(cancellationToken).ConfigureAwait(false))
                {
                    MarkReceiveUnconfirmed();
                    await new X6100AudioTransmitController(_transport).SetTransmitAsync(false, cancellationToken).ConfigureAwait(false);
                    if (await _x6100Controller.ReadIsTransmittingAsync(cancellationToken).ConfigureAwait(false))
                        throw new InvalidOperationException("X6100 всё ещё сообщает TX после STOP.");
                }
                ConfirmReceive();
            }
            else if (_safeRxUnconfirmed)
                throw new InvalidOperationException("Safe RX was not confirmed. Reconnect the radio and retry STOP.");
            await cancellationCallbacks.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { Interlocked.Decrement(ref _stopping); }
    }

    public async Task<SendCwResponse> SendCwAsync(
        SendCwRequest request,
        CancellationToken cancellationToken = default) =>
        await SendCwCoreAsync(request, isRobot: false, cancellationToken).ConfigureAwait(false);

    public async Task<SendCwResponse> SendRobotCwAsync(
        SendCwRequest request,
        CancellationToken cancellationToken = default) =>
        await SendCwCoreAsync(request, isRobot: true, cancellationToken).ConfigureAwait(false);

    private async Task<SendCwResponse> SendCwCoreAsync(
        SendCwRequest request,
        bool isRobot,
        CancellationToken cancellationToken)
    {
        (MorseKeyingPlan plan, RadioFrequency frequency, Icom7100CwTestOptions transmitOptions) =
            CreateTransmission(request, isRobot);
        int stopGeneration = Volatile.Read(ref _stopGeneration);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        using CancellationTokenSource send = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureReceiveConfirmed();
            lock (_sendSync)
            {
                EnsureNotShuttingDown();
                if (stopGeneration != _stopGeneration || _stopping != 0)
                    throw new InvalidOperationException("The transmission was cancelled by STOP. Submit a new command to continue.");
                _pendingSend = send;
            }
            if (_cwKeyer is null)
            {
                throw new InvalidOperationException(
                    _radioModelId.Equals(
                        AgentStationProfileStore.XieguX6100ModelId,
                        StringComparison.OrdinalIgnoreCase)
                        ? "Выберите USB-аудиовыход X6100 для передачи CW в настройках радио."
                        : "Connect the IC-7100 to the Agent first.");
            }

            AgentRadioStatus beforeTransmission = runtimeState
                .GetSnapshot(leaseManager.GetSummary())
                .Radio;
            await RequirePhysicalReceiveAsync(send.Token).ConfigureAwait(false);
            send.Token.ThrowIfCancellationRequested();
            MarkReceiveUnconfirmed();
            AgentStatusResponse transmitting = runtimeState.UpdateTransmission(
                isTransmitting: true,
                frequency.Hertz,
                RadioMode.Cw.ToString(),
                leaseManager.GetSummary());
            eventHub.Publish(
                AgentEventType.StatusChanged,
                isRobot
                    ? "Authorized QSO robot CW transmission started."
                    : "Confirmed manual CW transmission started.",
                    transmitting.Revision);
            bool transmissionCancelled = false;
            bool transmissionCompleted = false;
            try
            {
                await _cwKeyer.SendAtAsync(plan, frequency, transmitOptions.RfPowerLevel, send.Token)
                    .ConfigureAwait(false);
                transmissionCompleted = true;
            }
            catch (OperationCanceledException)
            {
                transmissionCancelled = true;
            }
            finally
            {
                bool safeRxConfirmed = _cwKeyer.LastReceiveConfirmed;
                if (safeRxConfirmed) ConfirmReceive();
                AgentStatusResponse idle = safeRxConfirmed
                    ? runtimeState.UpdateTransmission(
                        isTransmitting: false,
                        _cwKeyer.RestoredFrequency?.Hertz ?? beforeTransmission.FrequencyHz,
                        _cwKeyer.RestoredMode?.ToString() ?? beforeTransmission.Mode,
                        leaseManager.GetSummary())
                    : UpdateRadio(
                        new AgentRadioStatus(
                            _radioModelName,
                            AgentDeviceConnectionState.Faulted,
                            beforeTransmission.FrequencyHz,
                            beforeTransmission.Mode,
                            IsTransmitting: true,
                            TransmitInterlockEnabled: true,
                            LastError: "Safe RX was not confirmed. The radio state is unknown; new TX is blocked."),
                        AgentEventType.Error,
                        "CW transmission ended without confirmed RX; new TX is blocked.");
                eventHub.Publish(
                    (transmissionCompleted || transmissionCancelled) && _cwKeyer.LastRestoreSucceeded
                        ? AgentEventType.StatusChanged
                        : AgentEventType.Error,
                    transmissionCompleted || transmissionCancelled ? FormatTransmissionResult(
                        isRobot,
                        transmissionCancelled,
                        _cwKeyer.LastRestoreSucceeded,
                        _cwKeyer.LastMessagePartCount) : safeRxConfirmed
                            ? "Передача прервана. CAT подтвердил возврат в приём."
                            : "Передача прервана. Состояние трансивера не подтверждено.",
                    idle.Revision);
            }

            if (transmissionCancelled)
            {
                AgentLogMessages.CwCancelled(
                    logger,
                    isRobot ? "QSO-robot" : "manual",
                    plan.Text.Length,
                    request.WordsPerMinute,
                    _cwKeyer.LastRestoreSucceeded);
            }
            else if (isRobot)
            {
                AgentLogMessages.RobotCwCompleted(
                    logger,
                    plan.Text.Length,
                    request.WordsPerMinute,
                    _cwKeyer.LastRestoreSucceeded);
            }
            else
            {
                AgentLogMessages.ManualCwCompleted(
                    logger,
                    plan.Text.Length,
                    request.WordsPerMinute,
                    _cwKeyer.LastRestoreSucceeded);
            }
            return new SendCwResponse(
                Accepted: !transmissionCancelled && _cwKeyer.LastReceiveConfirmed &&
                    _cwKeyer.LastRestoreSucceeded,
                plan.Text.Length,
                request.WordsPerMinute,
                _cwKeyer.LastRestoreSucceeded,
                timeProvider.GetUtcNow());
        }
        finally
        {
            lock (_sendSync) _pendingSend = null;
            _gate.Release();
        }
    }

    private static string FormatTransmissionResult(
        bool isRobot,
        bool cancelled,
        bool restoreSucceeded,
        int messagePartCount)
    {
        string kind = isRobot ? "QSO robot transmission" : "Manual transmission";
        if (cancelled)
        {
            return restoreSucceeded
                ? $"{kind} stopped: CAT confirmed return to RX and radio restoration."
                : $"{kind} stopped, but radio restoration was not confirmed.";
        }

        return restoreSucceeded
            ? $"{kind} completed: CAT confirmed TX-to-RX for " +
                $"{messagePartCount} hardware blocks and restored the radio."
            : $"{kind} completed, but radio restoration was not confirmed.";
    }

    public static void ValidateSendCwRequest(SendCwRequest request) =>
        _ = CreateTransmission(request, isRobot: false);

    public static void ValidateRobotSendCwRequest(SendCwRequest request) =>
        _ = CreateTransmission(request, isRobot: true);

    private static (MorseKeyingPlan Plan, RadioFrequency Frequency, Icom7100CwTestOptions Options)
        CreateTransmission(SendCwRequest request, bool isRobot)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(
                request.Confirmation,
                isRobot
                    ? AgentProtocol.QsoRobotCwConfirmation
                    : AgentProtocol.ManualCwConfirmation,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                isRobot
                    ? "Separate QSO robot transmission permission is required."
                    : "Explicit manual transmission confirmation is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Text))
        {
            throw new ArgumentException(
                "A manual CW message cannot be empty.",
                nameof(request));
        }

        string text = request.Text.Trim().ToUpperInvariant();
        if (text.Length is < 1 or > AgentProtocol.MaximumConfirmedCwCharacters)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                $"A confirmed CW message must contain between 1 and " +
                $"{AgentProtocol.MaximumConfirmedCwCharacters} characters.");
        }

        if (request.WordsPerMinute is < 6 or > 48)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "IC-7100 speed must be between 6 and 48 WPM.");
        }

        MorseKeyingPlan plan = HumanizedCwKeyingPlanner.Create(
            text,
            request.WordsPerMinute,
            request.HumanizedTiming,
            request.TimingSeed);
        if (plan.TotalDuration >
            TimeSpan.FromSeconds(AgentProtocol.MaximumConfirmedCwDurationSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                $"Estimated CW duration must not exceed " +
                $"{AgentProtocol.MaximumConfirmedCwDurationSeconds} seconds.");
        }

        RadioFrequency frequency = new(request.FrequencyHz);
        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency);
        if (band is null || frequency < band.CwStart || frequency > band.CwEnd)
        {
            throw new InvalidOperationException(
                "Transmission is only allowed inside a reference CW segment of the selected band.");
        }

        Icom7100CwTestOptions transmitOptions = new(frequency, request.RfPowerLevel);
        return (plan, frequency, transmitOptions);
    }

    private async Task<AgentStatusResponse> RefreshCoreAsync(CancellationToken cancellationToken)
    {
        if (!IsConnected)
        {
            return runtimeState.GetSnapshot(leaseManager.GetSummary());
        }

        try
        {
            if (await ReadPhysicalTransmitAsync(cancellationToken).ConfigureAwait(false) && !_safeRxUnconfirmed)
                MarkReceiveUnconfirmed();
            if (_x6100Controller is not null)
            {
                X6100ReceiveState state = await _x6100Controller
                    .ReadStateAsync(cancellationToken)
                    .ConfigureAwait(false);
                return UpdateConnectedState(state);
            }

            Icom7100ReceiveState icomState = await _controller!
                .ReadStateAsync(cancellationToken)
                .ConfigureAwait(false);
            return await UpdateIcomStateAsync(icomState, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            await DisposeTransportAsync().ConfigureAwait(false);
            return UpdateFault(exception);
        }
    }

    private async Task<AgentStatusResponse> UpdateIcomStateAsync(Icom7100ReceiveState state, CancellationToken token)
    {
        Icom7100SplitMode split = _safeRxUnconfirmed ? Icom7100SplitMode.Unknown
            : await new Icom7100CwController(_transport!).ReadSplitModeAsync(token).ConfigureAwait(false);
        return UpdateRadio(
            new AgentRadioStatus(
                _radioModelName,
                AgentDeviceConnectionState.Connected,
                state.Frequency.Hertz,
                state.Mode.Mode.ToString(),
                IsTransmitting: false,
                TransmitInterlockEnabled: true,
                LastError: null)
            { SplitMode = split.ToString() },
            AgentEventType.StatusChanged,
            "IC-7100 state updated.");
    }

    private AgentStatusResponse UpdateConnectedState(X6100ReceiveState state) =>
        UpdateRadio(
            new AgentRadioStatus(
                "Xiegu X6100",
                AgentDeviceConnectionState.Connected,
                state.Frequency.Hertz,
                state.Mode.ToString(),
                IsTransmitting: false,
                TransmitInterlockEnabled: true,
                LastError: null),
            AgentEventType.StatusChanged,
            "Xiegu X6100 state updated.");

    private AgentStatusResponse UpdateFault(Exception exception)
    {
        string publicError = ToPublicError(exception);
        AgentLogMessages.RadioFault(logger, publicError);
        return UpdateRadio(
            new AgentRadioStatus(
                _radioModelName,
                AgentDeviceConnectionState.Faulted,
                FrequencyHz: null,
                Mode: null,
                IsTransmitting: false,
                TransmitInterlockEnabled: true,
                LastError: publicError),
            AgentEventType.Error,
            $"{_radioModelName} hardware session ended with an error.");
    }

    private AgentStatusResponse UpdateRadio(
        AgentRadioStatus radio,
        AgentEventType eventType,
        string eventMessage)
    {
        if (_safeRxUnconfirmed)
            radio = radio with
            {
                ConnectionState = AgentDeviceConnectionState.Faulted,
                IsTransmitting = true,
                LastError = "Safe RX was not confirmed. The radio state is unknown; new TX is blocked."
            };
        AgentStatusResponse before = runtimeState.GetSnapshot(leaseManager.GetSummary());
        AgentStatusResponse after = runtimeState.UpdateRadio(radio, leaseManager.GetSummary());
        if (after.Revision != before.Revision)
        {
            string? code = radio.ConnectionState switch
            {
                AgentDeviceConnectionState.NotConfigured =>
                    AgentEventCodes.RadioNotConfigured,
                AgentDeviceConnectionState.Faulted => AgentEventCodes.RadioFaulted,
                AgentDeviceConnectionState.Disconnected
                    when eventType is AgentEventType.Warning or AgentEventType.Error =>
                    AgentEventCodes.RadioDisconnected,
                AgentDeviceConnectionState.Disconnected => "radio.stopped",
                _ => null
            };
            eventHub.Publish(eventType, eventMessage, after.Revision, code: code);
        }

        return after;
    }

    private async Task DisposeTransportAsync()
    {
        if (_cwKeyer is not null)
        {
            await _cwKeyer.DisposeAsync().ConfigureAwait(false);
            _cwKeyer = null;
        }

        _controller = null;
        _x6100Controller = null;
        if (_transport is not null)
        {
            await _transport.DisposeAsync().ConfigureAwait(false);
            _transport = null;
        }
    }

    private async Task<bool> TryRestoreInitialStateAsync(CancellationToken cancellationToken = default)
    {
        // Нельзя менять частоту или режим, пока передатчик может оставаться включённым.
        if (_safeRxUnconfirmed) return false;
        if (!_receiverWasConfigured)
        {
            return true;
        }

        try
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            if (!IsConnected) return false;
            await RequirePhysicalReceiveAsync(deadline.Token).ConfigureAwait(false);
            if (_x6100Controller is not null && _x6100InitialState is not null)
            {
                await _x6100Controller.SetFrequencyAsync(
                        _x6100InitialState.Frequency,
                        deadline.Token)
                    .ConfigureAwait(false);
                await _x6100Controller.SetModeAsync(
                        _x6100InitialState.Mode,
                        _x6100InitialState.Filter,
                        deadline.Token)
                    .ConfigureAwait(false);
                await _x6100Controller.SetSquelchAsync(
                        _x6100InitialState.SquelchLevel,
                        deadline.Token)
                    .ConfigureAwait(false);
                if (await _x6100Controller.ReadStateAsync(deadline.Token).ConfigureAwait(false) != _x6100InitialState)
                    return false;
            }
            else if (_controller is not null && _initialState is not null)
            {
                await _controller.SetFrequencyAsync(_initialState.Frequency, deadline.Token)
                    .ConfigureAwait(false);
                await _controller.SetModeAsync(
                        _initialState.Mode.ModeCode,
                        _initialState.Mode.Filter,
                        deadline.Token)
                    .ConfigureAwait(false);
                await _controller.SetSquelchLevelAsync(
                        _initialState.SquelchLevel,
                        deadline.Token)
                    .ConfigureAwait(false);
                if (await _controller.ReadStateAsync(deadline.Token).ConfigureAwait(false) != _initialState)
                    return false;
            }
            else
            {
                return false;
            }
            AgentLogMessages.ReceiverRestored(logger);
            _receiverWasConfigured = false;
            return true;
        }
        catch (Exception exception) when (IsRecoverable(exception) || exception is OperationCanceledException)
        {
            return false;
        }
    }

    private void MarkReceiveUnconfirmed()
    {
        _safeRxUnconfirmed = true;
        safetyStore?.MarkUnconfirmed();
    }

    private async Task RequirePhysicalReceiveAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!await ReadPhysicalTransmitAsync(cancellationToken).ConfigureAwait(false)) return;
            throw new InvalidOperationException("The radio already reports TX. Use STOP before changing the radio.");
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            MarkReceiveUnconfirmed();
            UpdateFault(exception);
            throw;
        }
    }

    private Task<bool> ReadPhysicalTransmitAsync(CancellationToken token) =>
        _x6100Controller is not null ? _x6100Controller.ReadIsTransmittingAsync(token)
            : new Icom7100CwController(_transport!).ReadIsTransmittingAsync(token);

    private void ConfirmReceive()
    {
        safetyStore?.ConfirmReceive();
        _safeRxUnconfirmed = false;
    }

    private void PublishTransmitStarted() =>
        eventHub.Publish(AgentEventType.CwTransmitStarted, "CAT confirmed the physical start of CW transmission.",
            runtimeState.GetSnapshot(leaseManager.GetSummary()).Revision);

    private void EnsureReceiveConfirmed()
    {
        if (_safeRxUnconfirmed || Volatile.Read(ref _stopping) != 0)
            throw new InvalidOperationException("Safe RX was not confirmed. Use STOP before transmitting or changing the radio.");
    }

    private static RadioMode ToRadioMode(AgentRadioMode mode) => mode switch
    {
        AgentRadioMode.Cw => RadioMode.Cw,
        AgentRadioMode.CwReverse => RadioMode.CwReverse,
        AgentRadioMode.Usb => RadioMode.Usb,
        AgentRadioMode.Lsb => RadioMode.Lsb,
        AgentRadioMode.Am => RadioMode.Am,
        AgentRadioMode.Fm => RadioMode.Fm,
        AgentRadioMode.Data => RadioMode.Data,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
    };

    private static bool IsRecoverable(Exception exception) =>
        exception is ArgumentException or
            EndOfStreamException or
            InvalidOperationException or
            IOException or
            TimeoutException or
            UnauthorizedAccessException or
            Win32Exception or
            JsonException or FormatException;

    private string ToPublicError(Exception exception)
    {
        string model = _radioModelId.Equals(
            AgentStationProfileStore.XieguX6100ModelId,
            StringComparison.OrdinalIgnoreCase)
            ? "X6100"
            : "IC-7100";
        return exception switch
        {
            TimeoutException => $"{model} did not respond before the timeout.",
            UnauthorizedAccessException =>
                $"The {model} COM port is unavailable or in use by another program.",
            Win32Exception => $"The {model} COM port could not be opened.",
            IOException => $"Communication with the {model} COM port failed.",
            _ => $"The {model} hardware session could not be established."
        };
    }

    public async ValueTask DisposeAsync()
    {
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false))
        {
            // Даже зависший драйвер не должен бесконечно удерживать процесс при закрытии.
            _disposed = true;
            MarkReceiveUnconfirmed();
            if (_transport is { } transport)
            {
                try { await transport.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                catch (Exception exception) when (IsRecoverable(exception)) { }
            }
            AgentLogMessages.ReceiverRestoreFailed(logger);
            return;
        }
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            bool restored = await TryRestoreInitialStateAsync().ConfigureAwait(false);
            if (!restored)
            {
                AgentLogMessages.ReceiverRestoreFailed(logger);
            }

            await DisposeTransportAsync().ConfigureAwait(false);
            _initialState = null;
            _x6100InitialState = null;
            _receiverWasConfigured = false;
        }
        finally
        {
            _gate.Release();
        }
    }
}
