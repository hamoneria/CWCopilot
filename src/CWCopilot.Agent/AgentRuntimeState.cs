using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Agent;

public sealed class AgentRuntimeState(TimeProvider timeProvider)
{
    private readonly object _syncRoot = new();
    private long _revision = 1;
    private AgentRunMode _runMode = AgentRunMode.Manual;
    private AgentActivity _activity = AgentActivity.Idle;
    private AgentTxMeter? _txMeter;
    private AgentRadioStatus _radio = new(
        Model: null,
        AgentDeviceConnectionState.NotConfigured,
        FrequencyHz: null,
        Mode: null,
        IsTransmitting: false,
        TransmitInterlockEnabled: true,
        LastError: null);
    private AgentAudioStatus _audio = new(
        AgentDeviceConnectionState.NotConfigured,
        InputDisplayName: null,
        IsMonitoring: false,
        LastError: null);

    public DateTimeOffset StartedAtUtc { get; } = timeProvider.GetUtcNow();

    public AgentStatusResponse GetSnapshot(OperatorLeaseSummary? lease)
    {
        lock (_syncRoot)
        {
            return CreateSnapshot(lease);
        }
    }

    public AgentStatusResponse RequestStop(
        OperatorLeaseSummary? lease,
        bool safeStateConfirmed = true,
        bool? radioReceiveConfirmed = null,
        bool? audioStopped = null)
    {
        lock (_syncRoot)
        {
            _runMode = AgentRunMode.Manual;
            _activity = safeStateConfirmed ? AgentActivity.Idle : AgentActivity.Faulted;
            if (radioReceiveConfirmed ?? safeStateConfirmed)
            {
                _radio = _radio with { IsTransmitting = false };
            }
            else
            {
                _radio = _radio with
                {
                    ConnectionState = AgentDeviceConnectionState.Faulted,
                    IsTransmitting = true,
                    LastError = "Safe RX was not confirmed. The radio may still be transmitting; new TX is blocked."
                };
            }

            if (audioStopped ?? safeStateConfirmed)
                _audio = _audio with { IsMonitoring = false };

            _revision++;
            return CreateSnapshot(lease);
        }
    }

    public AgentStatusResponse SetRunMode(
        AgentRunMode runMode,
        OperatorLeaseSummary? lease)
    {
        lock (_syncRoot)
        {
            if (_runMode != runMode)
            {
                _runMode = runMode;
                _revision++;
            }

            return CreateSnapshot(lease);
        }
    }

    public AgentStatusResponse NotifyExternalChange(OperatorLeaseSummary? lease)
    {
        lock (_syncRoot)
        {
            _revision++;
            return CreateSnapshot(lease);
        }
    }

    public AgentStatusResponse ResetForStationProfile(
        string radioModel,
        OperatorLeaseSummary? lease,
        Icom7100Settings? hardware = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(radioModel);
        lock (_syncRoot)
        {
            _runMode = AgentRunMode.Manual;
            _activity = AgentActivity.Idle;
            _txMeter = null;
            _radio = new AgentRadioStatus(
                radioModel,
                string.IsNullOrWhiteSpace(hardware?.PortName)
                    ? AgentDeviceConnectionState.NotConfigured
                    : AgentDeviceConnectionState.Disconnected,
                FrequencyHz: null,
                Mode: null,
                IsTransmitting: false,
                TransmitInterlockEnabled: true,
                LastError: null);
            _audio = new AgentAudioStatus(
                HasAudioConfiguration(hardware)
                    ? AgentDeviceConnectionState.Disconnected
                    : AgentDeviceConnectionState.NotConfigured,
                InputDisplayName: hardware?.AudioInputDisplayName,
                IsMonitoring: false,
                LastError: null);
            _revision++;
            return CreateSnapshot(lease);
        }
    }

    public AgentStatusResponse UpdateRadio(
        AgentRadioStatus radio,
        OperatorLeaseSummary? lease)
    {
        ArgumentNullException.ThrowIfNull(radio);
        lock (_syncRoot)
        {
            if (_radio != radio)
            {
                _radio = radio;
                _activity = CurrentActivity();
                _revision++;
            }

            return CreateSnapshot(lease);
        }
    }

    public AgentStatusResponse UpdateAudio(
        AgentAudioStatus audio,
        OperatorLeaseSummary? lease)
    {
        ArgumentNullException.ThrowIfNull(audio);
        lock (_syncRoot)
        {
            if (_audio != audio)
            {
                _audio = audio;
                _activity = CurrentActivity();
                _revision++;
            }

            return CreateSnapshot(lease);
        }
    }

    public AgentStatusResponse UpdateTransmission(
        bool isTransmitting,
        long? frequencyHz,
        string? mode,
        OperatorLeaseSummary? lease)
    {
        lock (_syncRoot)
        {
            if (isTransmitting) _txMeter = null;
            _radio = _radio with
            {
                FrequencyHz = frequencyHz,
                Mode = mode,
                IsTransmitting = isTransmitting
            };
            _activity = CurrentActivity();
            _revision++;
            return CreateSnapshot(lease);
        }
    }

    internal void RecordTxMeter(Radio.Icom.Icom7100TxReading reading)
    {
        lock (_syncRoot)
        {
            if (!_radio.IsTransmitting || _radio.ConnectionState != AgentDeviceConnectionState.Connected ||
                _radio.FrequencyHz is not long hz) return;
            _txMeter = new(timeProvider.GetUtcNow(), hz, reading.SplitMode.ToString(),
                reading.PeakPo, reading.PeakSwr, reading.PoSamples, reading.SwrSamples, IsActive: true);
            _revision++;
        }
    }

    public static bool HasAudioConfiguration(Icom7100Settings? hardware) =>
        !string.IsNullOrWhiteSpace(hardware?.AudioInputId) ||
        !string.IsNullOrWhiteSpace(hardware?.AudioInputDisplayName) ||
        hardware?.AudioInputIndex is > 0;

    private AgentActivity CurrentActivity() =>
        _radio.ConnectionState == AgentDeviceConnectionState.Faulted ||
        _audio.ConnectionState == AgentDeviceConnectionState.Faulted ? AgentActivity.Faulted :
        _radio.IsTransmitting ? AgentActivity.Transmitting :
        _audio.IsMonitoring ? AgentActivity.Receiving : AgentActivity.Idle;

    private AgentStatusResponse CreateSnapshot(OperatorLeaseSummary? lease) =>
        new(
            AgentProtocol.Version,
            _revision,
            timeProvider.GetUtcNow(),
            _runMode,
            _activity,
            _radio,
            _audio,
            lease)
        {
            TxMeter = _txMeter is null ? null : _txMeter with
            {
                IsActive = _radio.IsTransmitting && _radio.ConnectionState == AgentDeviceConnectionState.Connected
            }
        };
}
