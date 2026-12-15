using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;
using CWCopilot.Contracts;
using CWCopilot.Runtime.Qso;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Agent;

public sealed class AgentAudioMonitorSession(
    AgentStationProfileStore stationStore,
    IAudioDeviceDiscovery audioDeviceDiscovery,
    IAgentAudioSamplerFactory samplerFactory,
    AgentRuntimeState runtimeState,
    OperatorLeaseManager leaseManager,
    AgentEventHub eventHub,
    ILogger<AgentAudioMonitorSession> logger,
    AgentAudioBroadcastHub? audioBroadcast = null,
    Icom7100AgentRadioSession? radioSession = null) : IAsyncDisposable
{
    private static readonly TimeSpan WarmupDuration = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan CaptureBlockDuration = TimeSpan.FromMilliseconds(100);
    private const int StatusUpdateIntervalFrames = 10;
    private const int LogHeartbeatIntervalFrames = 300;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _monitorCancellation;
    private Task? _monitorTask;
    private bool _disposed;
    private long _stopGeneration;
    private long _explicitStops;
    internal long ExplicitStops => Interlocked.Read(ref _explicitStops);
    private readonly object _decodeSync = new();
    private long _decodeGeneration;
    private bool _decodingSuspended;
    private IAgentAudioSampler? _activeSampler;
    private CancellationTokenSource? _preparationCancellation;
    private long _preparationStopGeneration;
    private readonly Dictionary<long, int> _pendingStops = [];
    private AgentCwReceptionSettings _receptionSettings = new();
    public AgentCwReceptionSettings ReceptionSettings => Volatile.Read(ref _receptionSettings);

    public async Task<AgentCwReceptionSettings> ConfigureReceptionAsync(AgentCwReceptionSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.SelectedToneFrequencyHz is double selected &&
            (!double.IsFinite(selected) || selected is < 300 or > 1200) || settings.MaximumSignals is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(settings));
        await stationStore.UpdateHardwareAsync(hardware => hardware with
        {
            CwDecoderToneFrequencyHz = settings.SelectedToneFrequencyHz,
            CwDecoderAutomaticTracking = settings.AutomaticToneTracking,
            CwDecoderMaximumSignals = settings.MaximumSignals
        }, cancellationToken).ConfigureAwait(false);
        Volatile.Write(ref _receptionSettings, settings);
        return settings;
    }

    public async Task<AgentCwReceptionSettings> GetReceptionSettingsAsync(CancellationToken cancellationToken = default)
    {
        Icom7100Settings hardware = (await stationStore.GetActiveAsync(cancellationToken).ConfigureAwait(false)).Hardware;
        AgentCwReceptionSettings settings = new(hardware.CwDecoderToneFrequencyHz,
            hardware.CwDecoderAutomaticTracking, Math.Clamp(hardware.CwDecoderMaximumSignals, 1, 4));
        return settings;
    }

    public Task<AgentStatusResponse> StartAsync(CancellationToken cancellationToken = default) =>
        StartAsync(null, cancellationToken);

    public async Task<AgentStatusResponse> StartAsync(
        long? expectedStopGeneration, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (expectedStopGeneration is long generation && generation != _stopGeneration)
                return runtimeState.GetSnapshot(leaseManager.GetSummary());
            if (_monitorTask is { IsCompleted: false })
            {
                if (expectedStopGeneration is not null && IsReceiveConfirmed())
                {
                    IAgentAudioSampler? activeSampler = _activeSampler;
                    try
                    {
                        if (activeSampler is not null)
                            await PrepareSamplerAsync(token => activeSampler.DiscardBufferedAudioAsync(token).AsTask(),
                                cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (IsRecoverable(exception) || exception is OperationCanceledException)
                    {
                        // Не показываем работающий RX после неподтверждённой/отменённой границы.
                        SuspendDecoder();
                        await StopCoreAsync().ConfigureAwait(false);
                        throw;
                    }
                    lock (_decodeSync)
                    {
                        _decodeGeneration++;
                        _decodingSuspended = !IsReceiveConfirmed();
                    }
                }
                return runtimeState.GetSnapshot(leaseManager.GetSummary());
            }

            CleanupCompletedMonitor();
            Icom7100Settings? settings;
            try
            {
                settings = (await stationStore.GetActiveAsync(cancellationToken)
                    .ConfigureAwait(false)).Hardware;
                Volatile.Write(ref _receptionSettings, await GetReceptionSettingsAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                return UpdateFault(ToPublicError(exception));
            }

            AudioDeviceInfo? device;
            try
            {
                device = ResolveInputDevice(settings);
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                return UpdateFault(ToPublicError(exception));
            }

            if (device is null)
            {
                bool configured = AgentRuntimeState.HasAudioConfiguration(settings);
                return UpdateAudio(
                    new AgentAudioStatus(
                        configured ? AgentDeviceConnectionState.Faulted : AgentDeviceConnectionState.NotConfigured,
                        settings?.AudioInputDisplayName,
                        IsMonitoring: false,
                        LastError: configured
                            ? "The saved USB audio input is unavailable. Check the USB connection."
                            : "Select the station audio input in settings."),
                    AgentEventType.Warning,
                    "Audio monitor did not start because the USB audio input is not configured.");
            }

            UpdateAudio(
                new AgentAudioStatus(
                    AgentDeviceConnectionState.Connecting,
                    device.DisplayName,
                    IsMonitoring: false,
                    LastError: null),
                AgentEventType.StatusChanged,
                "The Agent is connecting to the USB audio input.");

            IAgentAudioSampler? sampler = null;
            try
            {
                sampler = samplerFactory.Create(device.Id);
                await PrepareSamplerAsync(token => sampler.StartAsync(WarmupDuration, token),
                    cancellationToken).ConfigureAwait(false);
                lock (_decodeSync)
                {
                    _activeSampler = sampler;
                    _decodeGeneration++;
                    _decodingSuspended = !IsReceiveConfirmed();
                }
                _monitorCancellation = new CancellationTokenSource();
                CancellationToken monitorToken = _monitorCancellation.Token;
                _monitorTask = Task.Run(
                    () => MonitorAsync(
                        sampler,
                        device.DisplayName,
                        monitorToken),
                    CancellationToken.None);
                if (_monitorTask.IsCompleted)
                {
                    await _monitorTask.ConfigureAwait(false);
                    CleanupCompletedMonitor();
                    return runtimeState.GetSnapshot(leaseManager.GetSummary());
                }

                AgentStatusResponse status = UpdateAudio(
                    new AgentAudioStatus(
                        AgentDeviceConnectionState.Connected,
                        device.DisplayName,
                        IsMonitoring: true,
                        LastError: null),
                    AgentEventType.StatusChanged,
                    "Continuous CW audio monitoring started.");
                AgentLogMessages.AudioStarted(logger, device.DisplayName);
                return status;
            }
            catch (OperationCanceledException)
            {
                if (sampler is not null)
                {
                    await sampler.DisposeAsync().ConfigureAwait(false);
                }

                throw;
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                if (sampler is not null)
                {
                    await sampler.DisposeAsync().ConfigureAwait(false);
                }

                return UpdateFault(ToPublicError(exception));
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStatusResponse> StopAsync(
        CancellationToken cancellationToken = default) =>
        await StopAsync(null, cancellationToken).ConfigureAwait(false);

    public async Task<long> GetStopGenerationAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { ObjectDisposedException.ThrowIf(_disposed, this); return _stopGeneration; }
        finally { _gate.Release(); }
    }

    public async Task<AgentStatusResponse> StopAsync(long? expectedStopGeneration,
        CancellationToken cancellationToken = default)
    {
        long? pendingStop = RegisterPendingStop(expectedStopGeneration);
        try
        {
            await CancelPreparationAsync(expectedStopGeneration).ConfigureAwait(false);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (expectedStopGeneration is long generation && generation != _stopGeneration)
                    return runtimeState.GetSnapshot(leaseManager.GetSummary());
                _stopGeneration++;
                if (expectedStopGeneration is null) Interlocked.Increment(ref _explicitStops);
                SuspendDecoder();
                return await StopCoreAsync().ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        finally { UnregisterPendingStop(pendingStop); }
    }

    private long? RegisterPendingStop(long? expectedStopGeneration)
    {
        lock (_decodeSync)
        {
            long generation = Volatile.Read(ref _stopGeneration);
            if (expectedStopGeneration is long expected && expected != generation) return null;
            _pendingStops[generation] = _pendingStops.GetValueOrDefault(generation) + 1;
            return generation;
        }
    }

    private void UnregisterPendingStop(long? generation)
    {
        if (generation is not long value) return;
        lock (_decodeSync)
        {
            int remaining = _pendingStops[value] - 1;
            if (remaining == 0) _pendingStops.Remove(value);
            else _pendingStops[value] = remaining;
        }
    }

    private async Task PrepareSamplerAsync(Func<CancellationToken, Task> preparation, CancellationToken cancellationToken)
    {
        using CancellationTokenSource pending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_decodeSync)
        {
            // STOP мог прийти, пока Start ещё читал настройки под _gate.
            if (_pendingStops.ContainsKey(_stopGeneration))
                throw new OperationCanceledException("Запуск приёма отменён командой STOP.");
            _preparationCancellation = pending;
            _preparationStopGeneration = _stopGeneration;
        }
        try { await preparation(pending.Token).ConfigureAwait(false); }
        finally
        {
            lock (_decodeSync)
                if (ReferenceEquals(_preparationCancellation, pending)) _preparationCancellation = null;
        }
    }

    private Task CancelPreparationAsync(long? expectedStopGeneration)
    {
        lock (_decodeSync)
            return _preparationCancellation is not null &&
                (expectedStopGeneration is null || expectedStopGeneration == _preparationStopGeneration)
                ? _preparationCancellation.CancelAsync() : Task.CompletedTask;
    }

    public Task<long?> SuspendForTransmissionAsync(CancellationToken cancellationToken) =>
        SuspendAsync(false, cancellationToken);

    public Task<long?> SuspendForRadioChangeAsync(CancellationToken cancellationToken) =>
        SuspendAsync(true, cancellationToken);

    private async Task<long?> SuspendAsync(bool radioChange, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long? generation = _monitorTask is { IsCompleted: false } ? ++_stopGeneration : null;
            SuspendDecoder();
            if (radioChange) PublishBoundary();
            return generation;
        }
        finally { _gate.Release(); }
    }

    private bool IsReceiveConfirmed()
    {
        AgentRadioStatus radio = runtimeState.GetSnapshot(leaseManager.GetSummary()).Radio;
        return radioSession?.SafeRxUnconfirmed != true && !radio.IsTransmitting &&
            radio.ConnectionState != AgentDeviceConnectionState.Faulted;
    }

    private void SuspendDecoder()
    {
        lock (_decodeSync)
        {
            _decodingSuspended = true;
            _decodeGeneration++;
            _activeSampler?.DiscardBufferedAudio();
            PublishEmptyReception();
        }
    }

    private void PublishBoundary() => eventHub.Publish(AgentEventType.StatusChanged, "CW reception reset.",
        runtimeState.GetSnapshot(leaseManager.GetSummary()).Revision, code: CwReceiveGuard.BoundaryCode);

    private void PublishEmptyReception() => eventHub.Publish(AgentEventType.CwReceptionUpdated,
        "CW decoder suspended; audio capture continues.",
        runtimeState.GetSnapshot(leaseManager.GetSummary()).Revision,
        cwReception: new AgentCwReceptionFrame([], ReceptionSettings.SelectedToneFrequencyHz,
            ReceptionSettings.AutomaticToneTracking));

    private async Task MonitorAsync(
        IAgentAudioSampler sampler,
        string inputDisplayName,
        CancellationToken cancellationToken)
    {
        CwStreamingDecoder? decoder = null;
        CwLiveDecoder? liveDecoder = null;
        AgentCwReceptionSettings? previousSettings = null;
        long decoderGeneration = -1;
        long? receiveFrequency = null;
        string? receiveMode = null;
        bool faulted = false;
        bool interruptedReception = false;
        int blockCount = 0;
        try
        {
            while (true)
            {
                long captureGeneration;
                lock (_decodeSync) captureGeneration = _decodeGeneration;
                WasapiSampleBlock block = await sampler.CaptureAsync(
                        CaptureBlockDuration,
                        cancellationToken)
                    .ConfigureAwait(false);
                audioBroadcast?.Publish(block);
                AudioVisualizationAnalysis visualization = AudioVisualizationAnalyzer.Analyze(
                    block.Samples, block.SampleRate, block.Channels);
                AgentStatusResponse snapshot = runtimeState.GetSnapshot(leaseManager.GetSummary());
                eventHub.Publish(AgentEventType.AudioVisualizationUpdated, "USB audio visualization frame.",
                    snapshot.Revision, audioVisualization: new AgentAudioVisualizationFrame(
                        visualization.RmsDbfs, visualization.PeakDbfs, visualization.MinimumFrequencyHz,
                        visualization.MaximumFrequencyHz, visualization.SpectrumDbfs));
                lock (_decodeSync)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool changedRadio = decoderGeneration >= 0 && decoderGeneration == _decodeGeneration &&
                        (receiveFrequency != snapshot.Radio.FrequencyHz || receiveMode != snapshot.Radio.Mode);
                    if (decoderGeneration != _decodeGeneration || changedRadio)
                    {
                        decoder = null;
                        liveDecoder = null;
                        interruptedReception = false;
                        if (changedRadio) PublishBoundary();
                        decoderGeneration = _decodeGeneration;
                        receiveFrequency = snapshot.Radio.FrequencyHz;
                        receiveMode = snapshot.Radio.Mode;
                    }
                    // Ожидание CaptureAsync могло начаться во время TX, но после Clear вернуть уже новый RX.
                    // Проверяем происхождение самого PCM, чтобы не отрезать первые 100 мс ответа.
                    bool currentAudio = block.BufferGeneration is long blockGeneration && sampler.BufferGeneration is long currentGeneration
                        ? blockGeneration == currentGeneration : captureGeneration == _decodeGeneration;
                    if (_decodingSuspended || changedRadio || !currentAudio || !IsReceiveConfirmed())
                    {
                        decoder = null;
                        liveDecoder = null;
                        interruptedReception = false;
                    }
                    else
                    {
                        if (block.Discontinuity)
                        {
                            decoder = null;
                            liveDecoder = null;
                            interruptedReception = true;
                            PublishBoundary();
                            eventHub.Publish(AgentEventType.Warning, "Audio stream discontinuity; pending CW discarded.",
                                runtimeState.GetSnapshot(leaseManager.GetSummary()).Revision, code: "cw.discontinuity");
                        }
                        decoder ??= new CwStreamingDecoder(block.SampleRate, block.Channels,
                            new CwStreamingDecoderOptions { EmitOnSilence = true });
                        AgentCwReceptionSettings settings = ReceptionSettings;
                        if (previousSettings is not null && previousSettings != settings)
                        {
                            PublishBoundary();
                            // При выборе другого сигнала незавершённая реплика не переходит к роботу.
                            decoder = new CwStreamingDecoder(block.SampleRate, block.Channels,
                                new CwStreamingDecoderOptions { EmitOnSilence = true });
                            liveDecoder = null;
                        }
                        previousSettings = settings;
                        liveDecoder ??= new CwLiveDecoder(block.SampleRate, block.Channels);
                        CwLiveReception reception = liveDecoder.Push(block.Samples, settings.SelectedToneFrequencyHz,
                            settings.AutomaticToneTracking, settings.MaximumSignals);
                        // Поиск тона завершается на границе своих 100 мс, а входной PCM может
                        // приходить неполными кадрами. Сохраняем уже принятый первый элемент:
                        // конечный декодер фильтрует весь буфер по новому тону при завершении.
                        // Буфер по-прежнему ограничен 60 с; STOP, собственный TX, смена радио
                        // и ручной выбор сигнала сбрасывают его отдельными ветками выше.
                        decoder.TargetToneFrequency = reception.SelectedToneFrequencyHz;
                        if (interruptedReception && !decoder.MessageMayBeIncomplete) decoder.MarkDiscontinuity();
                        eventHub.Publish(
                            AgentEventType.CwReceptionUpdated,
                            "Preliminary CW reception; not a completed message.", snapshot.Revision,
                            cwReception: new AgentCwReceptionFrame(reception.Signals.Select(signal => new AgentCwReceptionSignal(
                                signal.ToneFrequencyHz, signal.Text, signal.Morse,
                                interruptedReception ? Math.Min(0.49, signal.Confidence) : signal.Confidence,
                                signal.IsKeyDown, signal.IsSelected, signal.WordsPerMinute, signal.Envelope)).ToArray(),
                                reception.SelectedToneFrequencyHz, settings.AutomaticToneTracking));
                        int discarded = decoder.DiscardedLongMessages;
                        PublishDecoded(decoder.Push(block.Samples));
                        interruptedReception = decoder.MessageMayBeIncomplete;
                        if (decoder.DiscardedLongMessages != discarded)
                            eventHub.Publish(AgentEventType.Warning,
                                "CW reception exceeded the message length limit; waiting for the transmission to end before decoding again.",
                                snapshot.Revision, code: "cw.message_too_long");
                    }
                }
                blockCount++;
                if (blockCount == 1 || blockCount % StatusUpdateIntervalFrames == 0)
                {
                    UpdateAudio(
                        new AgentAudioStatus(
                            AgentDeviceConnectionState.Connected,
                            inputDisplayName,
                            IsMonitoring: true,
                            LastError: null,
                            visualization.RmsDbfs,
                            visualization.PeakDbfs),
                        AgentEventType.StatusChanged,
                        "USB audio input level updated.");
                }
                if (blockCount % LogHeartbeatIntervalFrames == 0 && decoder is not null)
                {
                    AgentLogMessages.AudioHeartbeat(
                        logger,
                        visualization.RmsDbfs,
                        visualization.PeakDbfs);
                    CwStreamingDecoderStatistics statistics = decoder.Statistics;
                    AgentLogMessages.AudioDecoderHeartbeat(
                        logger,
                        statistics.WindowsAnalyzed,
                        statistics.StableToneWindows,
                        statistics.KeyedEnvelopeWindows,
                        statistics.DecodedCandidateWindows,
                        statistics.MaximumToneSnrDb,
                        statistics.MaximumStableToneFraction,
                        statistics.MaximumEnvelopeContrastDb);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // STOP, смена частоты и переход в TX обрывают реплику. Её нельзя считать
            // завершённой и передавать роботу как достоверный ответ корреспондента.
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            faulted = true;
            UpdateFault(ToPublicError(exception));
        }
        finally
        {
            lock (_decodeSync)
            {
                if (ReferenceEquals(_activeSampler, sampler)) _activeSampler = null;
            }
            PublishBoundary();
            await sampler.DisposeAsync().ConfigureAwait(false);
            if (!faulted)
            {
                UpdateAudio(
                    new AgentAudioStatus(
                        AgentDeviceConnectionState.Disconnected,
                        inputDisplayName,
                        IsMonitoring: false,
                        LastError: null),
                    AgentEventType.StatusChanged,
                    "Continuous CW audio monitoring stopped.");
                AgentLogMessages.AudioStopped(logger);
            }
        }
    }

    private void PublishDecoded(IReadOnlyList<CwAudioDecodeResult> decoded)
    {
        foreach (CwAudioDecodeResult result in decoded)
        {
            string text = NormalizeDecodedText(result.Text);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            AgentStatusResponse status = runtimeState.GetSnapshot(leaseManager.GetSummary());
            AgentDecodedCwMessage message = new(
                text,
                result.ToneFrequency,
                result.WordsPerMinute,
                result.EnvelopeContrastDb,
                status.Radio.FrequencyHz,
                result.Confidence);
            if (result.Confidence < 0.65)
            {
                eventHub.Publish(AgentEventType.Warning,
                    "CW signals overlap or reception confidence is low; automatic response was not triggered.",
                    status.Revision, code: "cw.low_confidence", uncertainCw: message);
                continue;
            }
            eventHub.Publish(
                AgentEventType.CwDecoded,
                "CW message decoded.",
                status.Revision,
                message);
            AgentLogMessages.CwDecoded(
                logger,
                text,
                result.ToneFrequency,
                result.WordsPerMinute);
        }
    }

    private AudioDeviceInfo? ResolveInputDevice(Icom7100Settings? settings)
    {
        if (settings is null)
        {
            return null;
        }

        return RadioAudioInputSelector.Select(
            audioDeviceDiscovery.DiscoverActiveDevices(),
            settings.AudioInputId,
            settings.AudioInputDisplayName,
            settings.AudioInputIndex);
    }

    private AgentStatusResponse UpdateFault(string publicError)
    {
        AgentLogMessages.AudioFault(logger, publicError);
        return UpdateAudio(
            new AgentAudioStatus(
                AgentDeviceConnectionState.Faulted,
                InputDisplayName: null,
                IsMonitoring: false,
                LastError: publicError),
            AgentEventType.Error,
            "CW audio monitoring ended with an error.");
    }

    private AgentStatusResponse UpdateAudio(
        AgentAudioStatus audio,
        AgentEventType eventType,
        string eventMessage)
    {
        AgentStatusResponse before = runtimeState.GetSnapshot(leaseManager.GetSummary());
        AgentStatusResponse after = runtimeState.UpdateAudio(audio, leaseManager.GetSummary());
        if (after.Revision != before.Revision)
        {
            string? code = audio.ConnectionState switch
            {
                AgentDeviceConnectionState.NotConfigured =>
                    AgentEventCodes.AudioNotConfigured,
                AgentDeviceConnectionState.Faulted => AgentEventCodes.AudioFaulted,
                AgentDeviceConnectionState.Disconnected
                    when eventType is AgentEventType.Warning or AgentEventType.Error =>
                    AgentEventCodes.AudioDisconnected,
                AgentDeviceConnectionState.Disconnected => "audio.stopped",
                _ => null
            };
            eventHub.Publish(eventType, eventMessage, after.Revision, code: code);
        }

        return after;
    }

    private async Task<AgentStatusResponse> StopCoreAsync()
    {
        if (_monitorCancellation is null || _monitorTask is null)
        {
            return await ReportStoppedAsync().ConfigureAwait(false);
        }

        _monitorCancellation.Cancel();
        await _monitorTask.ConfigureAwait(false);
        CleanupCompletedMonitor();
        return await ReportStoppedAsync().ConfigureAwait(false);
    }

    private async Task<AgentStatusResponse> ReportStoppedAsync()
    {
        Icom7100Settings hardware = (await stationStore.GetActiveAsync().ConfigureAwait(false)).Hardware;
        return UpdateAudio(new AgentAudioStatus(
            AgentRuntimeState.HasAudioConfiguration(hardware)
                ? AgentDeviceConnectionState.Disconnected
                : AgentDeviceConnectionState.NotConfigured,
            hardware.AudioInputDisplayName,
            IsMonitoring: false,
            LastError: null), AgentEventType.StatusChanged, "Continuous CW audio monitoring stopped.");
    }

    private void CleanupCompletedMonitor()
    {
        if (_monitorTask is not null && !_monitorTask.IsCompleted)
        {
            return;
        }

        _monitorCancellation?.Dispose();
        _monitorCancellation = null;
        _monitorTask = null;
    }

    private static string NormalizeDecodedText(string value) =>
        new(value.Where(static character => !char.IsControl(character)).Take(256).ToArray());

    private static bool IsRecoverable(Exception exception) =>
        exception is ArgumentException or
            COMException or
            InvalidOperationException or
            IOException or
            JsonException or
            NotSupportedException or
            TimeoutException or
            UnauthorizedAccessException or
            Win32Exception;

    private static string ToPublicError(Exception exception) => exception switch
    {
        UnauthorizedAccessException => "The USB audio input is in use by another program.",
        NotSupportedException => "The USB audio input format is not supported.",
        _ => "Continuous CW audio monitoring could not start."
    };

    public async ValueTask DisposeAsync()
    {
        await CancelPreparationAsync(null).ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _stopGeneration++;
            SuspendDecoder();
            await StopCoreAsync().ConfigureAwait(false);
            _disposed = true;
        }
        finally
        {
            _gate.Release();
        }
    }
}
