using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;

namespace CWCopilot.Application.Qso;

public sealed partial class StandardQsoAssistant
{
    public QsoAssistantSnapshot ExportState() => new(QsoAssistantSnapshot.CurrentVersion,
        _operatorProfile, Phase, RemoteCallsign, ReceivedRst, _sentRst, _pending, _outgoingCq,
        new(_defaultRst, _allowDirectedStart, _requireTurnEnd));

    public static StandardQsoAssistant RestoreState(OperatorProfile operatorProfile, QsoAssistantSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(operatorProfile);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Version != QsoAssistantSnapshot.CurrentVersion)
            throw new InvalidDataException("Версия сохранённого QSO не поддерживается.");
        if (snapshot.Operator is null || snapshot.Operator != operatorProfile)
            throw new InvalidDataException("Сохранённое QSO относится к другому профилю оператора.");
        if (snapshot.Policy is null || string.IsNullOrWhiteSpace(snapshot.Policy.DefaultRst) ||
            snapshot.Policy.DefaultRst.Length != 3 || TryGetRst("RST " + snapshot.Policy.DefaultRst) is null)
            throw new InvalidDataException("Сохранённое QSO содержит неверную политику рапортов.");
        if (!Enum.IsDefined(snapshot.Phase)) throw InvalidState();
        ValidateState(snapshot, operatorProfile);

        StandardQsoAssistant assistant = new(operatorProfile, snapshot.Policy.DefaultRst,
            snapshot.Policy.AllowDirectedStart, snapshot.Policy.RequireTurnEnd)
        {
            Phase = snapshot.Phase,
            RemoteCallsign = snapshot.RemoteCallsign,
            ReceivedRst = snapshot.ReceivedRst,
            _sentRst = snapshot.SentRst,
            _pending = snapshot.PendingSuggestion,
            _outgoingCq = snapshot.OutgoingCq
        };
        if (snapshot.PendingSuggestion is { } pending && !assistant.MatchesPendingPurpose(pending.Text))
            throw new InvalidDataException("Подготовленный текст не соответствует этапу сохранённого QSO.");
        return assistant;
    }

    private static void ValidateState(QsoAssistantSnapshot snapshot, OperatorProfile operatorProfile)
    {
        if (snapshot.ReceivedRst is not null && !IsNormalizedReport(snapshot.ReceivedRst) ||
            snapshot.SentRst is not null && !IsNormalizedReport(snapshot.SentRst)) throw InvalidState();

        bool beforeContact = snapshot.Phase is QsoPhase.Listening or QsoPhase.AwaitingCqTransmissionConfirmation or QsoPhase.AwaitingCallAnswer;
        if (beforeContact)
        {
            if (snapshot.RemoteCallsign is not null || snapshot.ReceivedRst is not null || snapshot.SentRst is not null ||
                snapshot.OutgoingCq != (snapshot.Phase != QsoPhase.Listening)) throw InvalidState();
        }
        else if (string.IsNullOrWhiteSpace(snapshot.RemoteCallsign) ||
                 !CqMessageParser.TryGetCallingStation("CQ DE " + snapshot.RemoteCallsign + " K", out string? parsedCallsign) ||
                 snapshot.RemoteCallsign != parsedCallsign || snapshot.RemoteCallsign == operatorProfile.Callsign)
            throw InvalidState();

        switch (snapshot.Phase)
        {
            case QsoPhase.AwaitingCallReplyConfirmation:
            case QsoPhase.AwaitingExchange:
                if (snapshot.OutgoingCq || snapshot.SentRst is not null || snapshot.ReceivedRst is not null) throw InvalidState();
                break;
            case QsoPhase.AwaitingExchangeConfirmation:
                if (snapshot.SentRst is not null || snapshot.OutgoingCq != (snapshot.ReceivedRst is null)) throw InvalidState();
                break;
            case QsoPhase.AwaitingClosing:
                if (snapshot.OutgoingCq != (snapshot.ReceivedRst is null)) throw InvalidState();
                break;
            case QsoPhase.AwaitingClosingConfirmation:
            case QsoPhase.Completed:
                if (!snapshot.OutgoingCq && snapshot.ReceivedRst is null) throw InvalidState();
                break;
        }

        QsoSuggestionKind? expected = snapshot.Phase switch
        {
            QsoPhase.AwaitingCqTransmissionConfirmation => QsoSuggestionKind.CallCq,
            QsoPhase.AwaitingCallReplyConfirmation => QsoSuggestionKind.AnswerCq,
            QsoPhase.AwaitingExchangeConfirmation => QsoSuggestionKind.SendExchange,
            QsoPhase.AwaitingClosingConfirmation => QsoSuggestionKind.CloseQso,
            _ => null
        };
        if (expected is null)
        {
            if (snapshot.PendingSuggestion is not null) throw InvalidState();
            return;
        }
        if (snapshot.PendingSuggestion is not { } pending || pending.Kind != expected ||
            pending.RemoteCallsign != (snapshot.RemoteCallsign ?? string.Empty) || !pending.RequiresConfirmation ||
            string.IsNullOrWhiteSpace(pending.Text) || pending.Text.Length > 4096 || pending.Explanation?.Length > 4096)
            throw InvalidState();
    }

    private static bool IsNormalizedReport(string value) => value.Length == 3 && TryGetRst("RST " + value) == value;
    private static InvalidDataException InvalidState() => new("Сохранённое QSO повреждено: этап, корреспондент или рапорты не согласованы.");
}
