using System.Collections.ObjectModel;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Domain.Qso;

namespace CWCopilot.Desktop.ViewModels;

public sealed record QsoTimelineRow(string Label, string Text, string Color);

public sealed partial class MainWindowViewModel
{
    private AgentRunMode? _requestedRunMode;
    private CWCopilot.Runtime.Qso.QsoRobotAgentRunner? _activeQsoRunner;
    private bool _refreshingQsoTimeline;
    private bool _qsoInterrupted;
    private OperatorActivity? _observedOperatorActivity;
    private string? _draftBeforeObservation;
    private (bool Visible, string Title, string Detail)? _completionBeforeObservation;
    private readonly List<OperatorTrafficItem> _qsoTrafficHistory = [];
    public ObservableCollection<QsoTimelineRow> QsoTimelineRows { get; } = [];
    private CWCopilot.AI.AiConversationTurn[] BuildAiHandoffHistory() => _qsoTrafficHistory
        .TakeLast(20)
        .Select(item => new CWCopilot.AI.AiConversationTurn(item.IsReceived
            ? CWCopilot.AI.AiConversationRole.RemoteOperator : CWCopilot.AI.AiConversationRole.LocalOperator, item.Text))
        .ToArray();
    public string QsoTimelineTitle => !IsAgentOnline ? UiText.Get("QsoTimelineOfflineTitle") :
        !HasControl && _observedOperatorActivity?.Presentation is { } observed ? observed.TimelineTitle :
        IsQsoCompletionVisible ? QsoCompletionTitle :
        _qsoInterrupted ? UiText.Get("QsoTimelineInterrupted") :
        string.IsNullOrWhiteSpace(QsoRemoteCallsign) || QsoRemoteCallsign == "—"
            ? UiText.Get(IsListening ? "QsoTimelineListening" : "QsoTimelineIdleTitle")
            : UiText.Format("QsoTimelineWith", QsoRemoteCallsign);

    private void RestoreQsoPresentation()
    {
        if (SupportsStationSession) return;
        if (_qsoAssistant is null) return;
        _pendingQsoSuggestion = _qsoAssistant.PendingSuggestion;
        QsoRemoteCallsign = _qsoAssistant.RemoteCallsign ?? "—";
        QsoPhaseText = FormatQsoPhase(_qsoAssistant.Phase);
        QsoExplanation = _pendingQsoSuggestion is { } suggestion
            ? DescribeQsoSuggestion(suggestion) : UiText.Get("QsoModeSwitchComplete");
        if (IsSemiAutomaticMode && _pendingQsoSuggestion is { } pending && string.IsNullOrWhiteSpace(TransmitText))
            TransmitText = pending.Text;
        RefreshQsoTimeline();
    }

    private void RefreshQsoTimeline()
    {
        if (_refreshingQsoTimeline) return;
        _refreshingQsoTimeline = true;
        try
        {
            QsoTimelineRows.Clear();
            if (RenderStationSessionTimeline()) return;
            if (IsAgentOnline && !HasControl && _observedOperatorActivity?.Presentation is { } observed)
            {
                foreach (var row in observed.TimelineRows)
                    QsoTimelineRows.Add(new(row.Label, row.Text, row.Color));
                OnPropertyChanged(nameof(QsoTimelineTitle));
                return;
            }
            foreach (OperatorTrafficItem item in _qsoTrafficHistory.TakeLast(8))
                QsoTimelineRows.Add(new(UiText.Get(item.IsReceived ? "QsoTimelineReceived" : "QsoTimelineSent"),
                    item.Text, "#91A3B3"));

            if (!IsAgentOnline)
            {
                QsoTimelineRows.Add(new(UiText.Get("StationDisconnected"),
                    UiText.Get("QsoDisconnectedDetail"), "#FFC477"));
            }
            else if (IsQsoCompletionVisible)
            {
                QsoTimelineRows.Add(new(QsoCompletionTitle, QsoCompletionDetail, "#58DFC0"));
            }
            else if (_qsoInterrupted)
            {
                QsoTimelineRows.Add(new(UiText.Get("QsoTimelineInterrupted"),
                    UiText.Get("QsoTimelineResume"), "#FFC477"));
            }
            else
            {
                if (!IsListening && !IsTransmitLiveActive && !_cqRobotActive && !_aiRobotActive)
                    QsoTimelineRows.Add(new(UiText.Get("QsoTimelineIdleTitle"),
                        StationReadinessSummary, "#FFC477"));
                string action = IsTransmitLiveActive ? UiText.Get("QsoTimelineTransmitting") :
                    _pendingQsoSuggestion is not null && !_cqRobotActive && !_aiRobotActive
                        ? UiText.Get("QsoTimelineReview") : IsAutomaticMode ? AutomationCurrentTitle : QsoPhaseText;
                string detail = IsTransmitLiveActive ? _transmitVisualizationPlan?.Text ?? TransmitText :
                    _pendingQsoSuggestion is not null && !_cqRobotActive && !_aiRobotActive
                        ? TransmitText : IsAutomaticMode ? AutomationCurrentDetail : QsoExplanation;
                if ((!IsAutomaticMode || IsTransmitLiveActive) &&
                    (_pendingQsoSuggestion is not null || IsListening || IsTransmitLiveActive || _operatorProfile is null))
                    QsoTimelineRows.Add(new("● " + action, detail, "#FFC477"));
                if (_qsoAssistant is { } assistant)
                    foreach (var turn in assistant.PreviewRemainingTransmissions(IsAutomaticMode && _cqRobotInitiateCq))
                        QsoTimelineRows.Add(new(UiText.Get(turn.IsReceived
                            ? "QsoTimelineExpectedRx" : "QsoTimelineExpectedTx"), turn.Text, "#72CBB0"));
                if (_qsoAssistant is not null)
                    QsoTimelineRows.Add(new(UiText.Get("QsoTimelineFinish"),
                        UiText.Get("QsoTimelineFinishDetail"), "#72CBB0"));
            }
            OnPropertyChanged(nameof(QsoTimelineTitle));
        }
        finally { _refreshingQsoTimeline = false; }
    }
}
