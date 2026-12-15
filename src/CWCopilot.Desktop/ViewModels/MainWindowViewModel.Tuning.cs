using System.Globalization;
using System.Net;
using System.Net.Http;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Domain.Radio;

namespace CWCopilot.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private long _lastStatusRevision = -1;
    private AgentRadioMode? _confirmedMode;
    private bool _tuningEdited;
    private bool _x6100BandFilter;
    private long _statusCheckTicks;

    public bool HasPendingTuning => _tuningEdited && _confirmedRadioFrequencyHz is not null;
    public bool ReceiveControlBusy => IsAgentOnline && !HasControl && _observedLease is not null;
    public bool ShowReceiveBlock => ReceiveControlBusy && !IsListening && !IsStationTransmitting && !HasRadioSafetyFault;
    private bool MayRequestControl => !_readOnlyObserver && _operatorCredentialAllowed;
    public bool CanRequestHandoff => MayRequestControl && !ServerAutomationActive;
    public string ControlButtonText => UiText.Get(_handoffClaimToken is not null ? "HandoffWaiting" :
        ReceiveControlBusy && CanRequestHandoff ? "RequestControl" : "TakeControl");
    public string ReceiveBlockReason => _observedLease is not { } lease ? string.Empty :
        _handoffClaimToken is not null ? UiText.Format("HandoffWaitingForOwner", UiText.DescribeClientName(lease.ClientName)) :
        !MayRequestControl ? UiText.Format("ReceiveOwnedReadOnly", UiText.DescribeClientName(lease.ClientName)) :
        ServerAutomationActive ? UiText.Get("ReceiveAutomationBusy") :
        UiText.Format("ReceiveOwned", UiText.DescribeClientName(lease.ClientName));

    private bool MatchesStationTuning() =>
        _confirmedRadioFrequencyHz is long hz &&
        long.TryParse(FrequencyText, NumberStyles.None, CultureInfo.InvariantCulture, out long draft) &&
        draft == hz && (_confirmedMode is null || SelectedMode == _confirmedMode);

    private void TuningEdited()
    {
        if (_applyingOperatingPreferences) return;
        _tuningEdited = !MatchesStationTuning();
        OnPropertyChanged(nameof(HasPendingTuning));
    }

    private void ClearStationTuning()
    {
        SplitDisplay = "";
        TxMeter = null;
        _confirmedRadioFrequencyHz = null;
        _confirmedMode = null;
        RadioState = UiText.Get("StationDisconnected");
        OnPropertyChanged(nameof(ConfirmedRadioFrequencyHz));
        OnPropertyChanged(nameof(HasPendingTuning));
    }

    private void ApplyStationTuning(AgentRadioStatus radio)
    {
        string model = radio.Model ?? UiText.Get("Radio");
        if (radio.ConnectionState != AgentDeviceConnectionState.Connected ||
            radio.FrequencyHz is not (>= RadioFrequency.MinimumHertz and <= RadioFrequency.MaximumHertz))
        {
            ClearStationTuning();
            RadioState = $"{model} · {DescribeDeviceConnectionState(radio.ConnectionState)}" +
                (radio.LastError is { Length: > 0 } error ? " · " + UiText.DescribeDeviceError(error, "AlertCat") : "");
            return;
        }

        long hz = radio.FrequencyHz.Value;
        _confirmedRadioFrequencyHz = hz;
        _confirmedMode = Enum.TryParse(radio.Mode, true, out AgentRadioMode mode) &&
            AvailableModes.Contains(mode) ? mode : null;
        BandSelectionItem? band = AvailableBands.FirstOrDefault(b => b.Recommendation.Contains(new RadioFrequency(hz)));
        string source = UiText.Get(IsSimulationAgent || IsTrainingStation ? "StationTuning" : "CatReadback");
        string bandText = band is null ? "" : band.Name + " · ";
        RadioState = $"{model} · {source}\n{bandText}{FormatFrequency(hz)} · {radio.Mode?.ToUpperInvariant() ?? "?"}";
        OnPropertyChanged(nameof(ConfirmedRadioFrequencyHz));

        // Черновик хранится только до совпадения с подтверждённой настройкой.
        if (!radio.IsTransmitting && (!_tuningEdited || MatchesStationTuning()))
            FollowStationTuning();
        else OnPropertyChanged(nameof(HasPendingTuning));
    }

    internal void FollowStationTuning()
    {
        if (_confirmedRadioFrequencyHz is not long hz) return;
        BandSelectionItem? band = AvailableBands.FirstOrDefault(b => b.Recommendation.Contains(new RadioFrequency(hz)));
        bool applying = _applyingOperatingPreferences;
        _applyingOperatingPreferences = true;
        try
        {
            if (_selectedBand != band)
            {
                _selectedBand = band;
                BandHint = band?.CwRange ?? UiText.Get("OutsideBand");
                OnPropertyChanged(nameof(SelectedBand));
                NotifyTransmitPowerLimitChanged();
                if (band is not null) ApplyBandOperatingPreferences(band);
            }
            FrequencyText = hz.ToString(CultureInfo.InvariantCulture);
            if (_confirmedMode is { } mode) SelectedMode = mode;
            _tuningEdited = false;
            OnPropertyChanged(nameof(HasPendingTuning));
        }
        finally { _applyingOperatingPreferences = applying; }
    }

    private void NotifyReceiveAccess()
    {
        OnPropertyChanged(nameof(StationReadinessSummary));
        OnPropertyChanged(nameof(ReceiveControlBusy));
        OnPropertyChanged(nameof(ShowReceiveBlock));
        OnPropertyChanged(nameof(ReceiveBlockReason));
        OnPropertyChanged(nameof(ControlButtonText));
        OnPropertyChanged(nameof(CanRequestHandoff));
        OnPropertyChanged(nameof(WorkspaceStateDetail));
        OnPropertyChanged(nameof(WorkspaceStateTitle));
        OnPropertyChanged(nameof(ReceptionPreviewText));
        OnPropertyChanged(nameof(WorkspaceStateColor));
    }

    // При выключенном аудио события могут отсутствовать даже после истечения аренды.
    internal async Task CheckStationStatusAsync(CancellationToken token)
    {
        // Во время отправки UI занят, но состояние уже есть в памяти станции. CAT здесь не опрашиваем.
        bool followTx = (_ownsActiveTransmission || IsStationTransmitting) && !_radioSafetyFault;
        if (!IsAgentOnline || _disposed || _closeRequested || (IsBusy && !followTx) ||
            Environment.TickCount64 - _statusCheckTicks < (followTx ? 450 : 3000)) return;
        _statusCheckTicks = Environment.TickCount64;
        long generation = _stationServerGeneration;
        AgentStatusResponse status = await _agent.GetStatusAsync(token).ConfigureAwait(true);
        if (IsAgentOnline && generation == _stationServerGeneration && !_disposed && !_closeRequested)
            ApplyStatus(status);
    }

    private async Task<AgentStatusResponse> RequestReceptionAsync(ConfigureReceiveRequest configuration)
    {
        try
        {
            return await _agent.StartReceiveAsync(configuration, _lifetimeToken).ConfigureAwait(true);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            ApplyStatus(await _agent.GetStatusAsync(_lifetimeToken).ConfigureAwait(true));
            if (ReceiveControlBusy) throw new InvalidOperationException(ReceiveBlockReason, exception);
            if (AgentApiClient.GetErrorCode(exception) == "receive.operator_busy" ||
                exception.Message.StartsWith("The station operator currently has control", StringComparison.Ordinal))
                throw new InvalidOperationException(UiText.Get("ReceiveControlChanged"), exception);
            throw;
        }
    }

    private void VerifyReceiveResult(AgentStatusResponse status, ConfigureReceiveRequest configuration)
    {
        ApplyStatus(status);
        if (ReceiveControlBusy) throw new InvalidOperationException(ReceiveBlockReason);
        if (!IsListening || _confirmedRadioFrequencyHz != configuration.FrequencyHz || _confirmedMode != configuration.Mode)
            throw new InvalidOperationException(UiText.Get("ReceiveNotConfirmed"));
    }
}
