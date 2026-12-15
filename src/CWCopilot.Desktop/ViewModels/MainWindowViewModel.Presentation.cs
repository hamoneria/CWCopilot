using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private AgentStatusResponse? _presentationStatus;
    private AgentCwReceptionFrame? _receptionPreview;
    private bool _hasUncertainReception;
    private AgentCwReceptionSignal? _uncertainReception;
    private DateTimeOffset _uncertainReceptionUntil;
    public bool IsTrainingStation { get; private set; }

    private void ApplyPresentationSettings(AgentSettingsResponse settings)
    {
        IsTrainingStation = settings.IsTraining;
        OnPropertyChanged(nameof(IsTrainingStation));
    }

    public bool HasRadioSafetyFault => _radioSafetyFault;
    public bool IsStationTransmitting => IsTransmitLiveActive || _presentationStatus?.Radio.IsTransmitting == true;
    public string WorkspaceStateColor => HasRadioSafetyFault ? "#FF7886" :
        !IsAgentOnline || ShowReceiveBlock ? "#FFCB80" : IsStationTransmitting ? "#FF7886" :
        IsListening ? "#42E3BA" : "#9EB5C8";
    public string WorkspaceStateTitle => UiText.Get(HasRadioSafetyFault ? "WorkspaceRadioFault" :
        !IsAgentOnline ? "WorkspaceOffline" : IsStationTransmitting ? "WorkspaceTransmitting" :
        ShowReceiveBlock ? "ReceiveBlockedTitle" : IsListening ? "WorkspaceReceiving" : "WorkspaceReceiveOff");
    public string WorkspaceStateDetail => !IsAgentOnline ? UiText.Get("ClientOfflineHelp") :
        HasRadioSafetyFault ? UiText.Get("WorkspaceRadioFaultDetail") :
        _presentationStatus?.Radio.IsTransmitting == true ? UiText.Get("WorkspaceRadioTransmitting") :
        ShowReceiveBlock ? ReceiveBlockReason :
        IsListening ? UiText.Get(HasControl ? "WorkspaceOperatorListening" : "WorkspaceObserverListening") :
        UiText.Get("WorkspaceStartReceive");

    public double? ReceptionSelectedToneHz => _receptionPreview?.SelectedToneFrequencyHz;
    public float[]? ReceptionEnvelope => _receptionPreview?.Signals.FirstOrDefault(signal => signal.IsSelected)?.Envelope;
    private AgentCwReceptionSignal? DisplayReceptionSignal =>
        _receptionPreview?.Signals.FirstOrDefault(signal => signal.IsSelected && signal.Text.Length > 0) ?? _uncertainReception;
    public string ReceptionPreviewText => ShowReceiveBlock ? UiText.Get("ReceiveBlockedTitle") : !IsListening ? UiText.Get("LiveReceiveOff") :
        DisplayReceptionSignal?.Text is { Length: > 0 } text
            ? text : UiText.Get("LiveWaitingForCw");
    public string ReceptionPreviewMorse => _receptionPreview?.Signals.FirstOrDefault(signal => signal.IsSelected)?.Morse ?? "";
    public string ReceptionPreviewColor => _hasUncertainReception ? "#FFC477" : "#77E6D0";
    public string ReceptionSignalSummary => (DisplayReceptionSignal ?? _receptionPreview?.Signals.FirstOrDefault(signal => signal.IsSelected)) is { } selected
        ? _hasUncertainReception ? UiText.Get("LiveUncertainReception") : UiText.Format("LiveSignalSummary", selected.ToneFrequencyHz, selected.WordsPerMinute,
            Math.Clamp(selected.Confidence, 0, 1) * 100)
        : UiText.Get(HasControl ? "LiveDecoderBand" : "LiveObservingSignals");

    private void InitializePresentation()
    {
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(IsAgentOnline) or nameof(IsListening) or
                nameof(HasControl) or nameof(IsTransmitLiveActive))
            {
                if (!IsListening || !IsAgentOnline) { _receptionPreview = null; _hasUncertainReception = false; _uncertainReception = null; }
                RaisePresentationProperties();
                RaiseReceptionProperties();
            }
        };
    }

    private void ApplyPresentationStatus(AgentStatusResponse status)
    {
        _presentationStatus = status;
        RaisePresentationProperties();
    }

    private void ApplyReceptionPreview(AgentCwReceptionFrame frame)
    {
        _receptionPreview = frame;
        AgentCwReceptionSignal? selected = frame.Signals.FirstOrDefault(signal => signal.IsSelected);
        if (DateTimeOffset.UtcNow >= _uncertainReceptionUntil || selected is { Text.Length: > 0 } &&
            (selected.Confidence >= 0.65 || selected.Text != _uncertainReception?.Text)) _uncertainReception = null;
        _hasUncertainReception = _uncertainReception is not null || selected?.Confidence is < 0.65;
        RaiseReceptionProperties();
    }

    private void ApplyUncertainReception(AgentDecodedCwMessage message)
    {
        _hasUncertainReception = true;
        _uncertainReception = new AgentCwReceptionSignal(message.ToneFrequencyHz, message.Text, "", message.Confidence,
            false, true, message.WordsPerMinute);
        _uncertainReceptionUntil = DateTimeOffset.UtcNow.AddSeconds(10);
        _receptionPreview = new AgentCwReceptionFrame(
            [_uncertainReception], message.ToneFrequencyHz, true);
        RaiseReceptionProperties();
    }

    public async Task SelectReceptionToneAsync(double? frequencyHz)
    {
        if (!HasControl || _controlLeaseToken is not { } token || !IsAgentOnline) return;
        await RunUiOperationAsync(UiText.Get("LiveSelectingSignal"), async () =>
        {
            await _agent.ConfigureCwReceptionAsync(token, new AgentCwReceptionSettings(
                frequencyHz, AutomaticToneTracking: true, MaximumSignals: 3), _lifetimeToken).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private void RaisePresentationProperties()
    {
        OnPropertyChanged(nameof(HasRadioSafetyFault));
        OnPropertyChanged(nameof(IsStationTransmitting));
        OnPropertyChanged(nameof(WorkspaceStateColor));
        OnPropertyChanged(nameof(WorkspaceStateTitle));
        OnPropertyChanged(nameof(WorkspaceStateDetail));
    }

    private void RaiseReceptionProperties()
    {
        OnPropertyChanged(nameof(ReceptionSelectedToneHz));
        OnPropertyChanged(nameof(ReceptionEnvelope));
        OnPropertyChanged(nameof(ReceptionPreviewText));
        OnPropertyChanged(nameof(ReceptionPreviewMorse));
        OnPropertyChanged(nameof(ReceptionPreviewColor));
        OnPropertyChanged(nameof(ReceptionSignalSummary));
    }
}
