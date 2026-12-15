using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;

namespace CWCopilot.Application.Qso;

public sealed partial class StandardQsoAssistant
{
    private readonly OperatorProfile _operatorProfile;
    private readonly string _defaultRst;
    private string? _sentRst;
    private QsoSuggestion? _pending;
    private bool _outgoingCq;
    private readonly bool _allowDirectedStart;
    private readonly bool _requireTurnEnd;

    public StandardQsoAssistant(OperatorProfile operatorProfile, string defaultRst = "599", bool allowDirectedStart = false, bool requireTurnEnd = false)
    {
        ArgumentNullException.ThrowIfNull(operatorProfile);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultRst);
        _operatorProfile = operatorProfile;
        _defaultRst = defaultRst.Trim();
        _allowDirectedStart = allowDirectedStart;
        _requireTurnEnd = requireTurnEnd;
    }

    public QsoPhase Phase { get; private set; } = QsoPhase.Listening;

    public string? RemoteCallsign { get; private set; }

    public string? ReceivedRst { get; private set; }

    public string SentRst => _sentRst ?? _defaultRst;

    public QsoSuggestion? PendingSuggestion => _pending;

    public bool MatchesPendingPurpose(string text)
    {
        if (_pending is null || string.IsNullOrWhiteSpace(text)) return false;
        if (_pending.Kind == QsoSuggestionKind.CallCq)
            return CqMessageParser.TryGetCallingStation(text, out string? call) &&
                string.Equals(call, _operatorProfile.Callsign, StringComparison.OrdinalIgnoreCase);
        if (!CqMessageParser.MatchesAddresses(text, _operatorProfile.Callsign, _pending.RemoteCallsign)) return false;
        if (_pending.Kind == QsoSuggestionKind.AnswerCq &&
            (!CqMessageParser.ContainsCallsign(text, _operatorProfile.Callsign) ||
             !CqMessageParser.ContainsCallsign(text, _pending.RemoteCallsign))) return false;
        return _pending.Kind switch
        {
            QsoSuggestionKind.SendExchange => TryGetRst(text) is not null && !ContainsToken(text, "AGN"),
            QsoSuggestionKind.CloseQso => ContainsClosingToken(text),
            _ => HasTurnEnd(text)
        };
    }

    public void UpdatePendingText(string text)
    {
        if (MatchesPendingPurpose(text)) _pending = _pending! with { Text = text };
    }

    public QsoSuggestion PrepareOutgoingCq()
    {
        if (_pending?.Kind == QsoSuggestionKind.CallCq)
        {
            return _pending;
        }

        if (Phase is not (QsoPhase.Listening or QsoPhase.AwaitingCallAnswer))
        {
            throw new InvalidOperationException(
                "Сначала завершите текущую связь или сбросьте QSO, чтобы подготовить новый CQ.");
        }

        if (Phase == QsoPhase.Listening)
        {
            _outgoingCq = true;
        }

        Phase = QsoPhase.AwaitingCqTransmissionConfirmation;
        _pending = new QsoSuggestion(
            QsoSuggestionKind.CallCq,
            string.Empty,
            $"CQ CQ DE {_operatorProfile.Callsign} {_operatorProfile.Callsign} K",
            RequiresConfirmation: true,
            Explanation:
                "A general CQ call is ready. Transmission requires separate operator confirmation.");
        return _pending;
    }

    public QsoSuggestion? ProcessReceived(string text, bool allowShortReply = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (_requireTurnEnd && !HasTurnEnd(text)) return null;
        if (_pending is not null)
        {
            return _pending;
        }

        if (Phase == QsoPhase.Listening &&
            CqMessageParser.TryGetCallingStation(text, out string? callsign) &&
            !string.Equals(callsign, _operatorProfile.Callsign, StringComparison.OrdinalIgnoreCase))
        {
            _outgoingCq = false;
            RemoteCallsign = callsign;
            Phase = QsoPhase.AwaitingCallReplyConfirmation;
            return SetPending(
                QsoSuggestionKind.AnswerCq,
                $"{callsign} DE {_operatorProfile.Callsign} {_operatorProfile.Callsign} K");
        }

        if ((Phase == QsoPhase.AwaitingCallAnswer || (_allowDirectedStart && Phase == QsoPhase.Listening)) &&
            CqMessageParser.TryGetRemoteStation(
                text,
                _operatorProfile.Callsign,
                out string? answeringCallsign))
        {
            _outgoingCq = true;
            RemoteCallsign = answeringCallsign;
            Phase = QsoPhase.AwaitingExchangeConfirmation;
            return SetPending(QsoSuggestionKind.SendExchange, BuildExchange(answeringCallsign!));
        }

        if (RemoteCallsign is null) return null;
        bool addressed = CqMessageParser.TryGetRemoteStation(text, _operatorProfile.Callsign, out string? sender) &&
            string.Equals(sender, RemoteCallsign, StringComparison.OrdinalIgnoreCase);
        if (!addressed && !(allowShortReply && IsShortReply(text))) return null;

        string? receivedReport = TryGetRst(text);
        if (Phase == QsoPhase.AwaitingExchange && receivedReport is not null)
        {
            ReceivedRst = receivedReport;
            Phase = QsoPhase.AwaitingExchangeConfirmation;
            return SetPending(QsoSuggestionKind.SendExchange, BuildExchange(RemoteCallsign));
        }

        if (Phase == QsoPhase.AwaitingClosing &&
            (ContainsClosingToken(text) || (_outgoingCq && receivedReport is not null)))
        {
            ReceivedRst ??= receivedReport;
            Phase = QsoPhase.AwaitingClosingConfirmation;
            return SetPending(
                QsoSuggestionKind.CloseQso,
                $"{RemoteCallsign} DE {_operatorProfile.Callsign} TU 73 SK");
        }

        return null;
    }

    public QsoSuggestion? PrepareClosingRepeat(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (_pending is not null)
        {
            return _pending;
        }

        if (Phase != QsoPhase.Completed ||
            RemoteCallsign is null ||
            !CqMessageParser.TryGetRemoteStation(text, _operatorProfile.Callsign, out string? sender) ||
            !string.Equals(sender, RemoteCallsign, StringComparison.OrdinalIgnoreCase) ||
            !ContainsClosingToken(text))
        {
            return null;
        }

        Phase = QsoPhase.AwaitingClosingConfirmation;
        return SetPending(
            QsoSuggestionKind.CloseQso,
            $"{RemoteCallsign} DE {_operatorProfile.Callsign} TU 73 SK");
    }

    public bool TryRegisterTransmittedCq(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (Phase is not (QsoPhase.Listening or QsoPhase.AwaitingCallReplyConfirmation or QsoPhase.Completed) ||
            !CqMessageParser.TryGetCallingStation(text, out string? callsign) ||
            !string.Equals(
                callsign,
                _operatorProfile.Callsign,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Reset();
        QsoSuggestion suggestion = PrepareOutgoingCq();
        ConfirmSent(suggestion, text);
        return true;
    }

    public void ConfirmSent(QsoSuggestion suggestion) =>
        ConfirmSent(suggestion, suggestion.Text);

    public void ConfirmSent(QsoSuggestion suggestion, string transmittedText)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        ArgumentException.ThrowIfNullOrWhiteSpace(transmittedText);
        if (_pending != suggestion || !MatchesPendingPurpose(transmittedText))
        {
            throw new InvalidOperationException("The suggestion is not the pending QSO response.");
        }

        Phase = suggestion.Kind switch
        {
            QsoSuggestionKind.CallCq => QsoPhase.AwaitingCallAnswer,
            QsoSuggestionKind.AnswerCq => QsoPhase.AwaitingExchange,
            QsoSuggestionKind.SendExchange => QsoPhase.AwaitingClosing,
            QsoSuggestionKind.CloseQso => QsoPhase.Completed,
            _ => throw new ArgumentOutOfRangeException(nameof(suggestion))
        };
        if (suggestion.Kind == QsoSuggestionKind.SendExchange) _sentRst = TryGetRst(transmittedText);
        _pending = null;
    }

    public void Reset()
    {
        Phase = QsoPhase.Listening;
        RemoteCallsign = null;
        ReceivedRst = null;
        _sentRst = null;
        _outgoingCq = false;
        _pending = null;
    }

    private QsoSuggestion SetPending(QsoSuggestionKind kind, string text)
    {
        _pending = new QsoSuggestion(
            kind,
            RemoteCallsign!,
            text,
            RequiresConfirmation: true,
            Explanation: kind switch
            {
                QsoSuggestionKind.CallCq =>
                    "A general CQ call is ready.",
                QsoSuggestionKind.AnswerCq =>
                    "A CQ and caller callsign were detected. A reply is ready.",
                QsoSuggestionKind.SendExchange =>
                    "Your callsign was found in the received text. RST and profile data are ready.",
                QsoSuggestionKind.CloseQso =>
                    "TU/73/SK was detected. A standard QSO closing is ready.",
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            });
        return _pending;
    }

    public IReadOnlyList<(bool IsReceived, string Text)> PreviewRemainingTransmissions(bool planOutgoingCq = false)
    {
        if (Phase == QsoPhase.Completed) return [];
        string remote = RemoteCallsign ?? "[CALL]";
        string own = _operatorProfile.Callsign;
        string remoteReport = $"{own} DE {remote} R UR RST [RST] [RST] BK";
        string remoteClosing = $"{own} DE {remote} TU 73 SK";
        string ownClosing = $"{remote} DE {own} TU 73 SK";
        bool outgoing = _outgoingCq || (Phase == QsoPhase.Listening && planOutgoingCq);
        List<(bool IsReceived, string Text)> turns = outgoing
            ? [(true, $"{own} DE {remote} {remote} K"), (false, BuildExchange(remote)),
                (true, remoteReport), (false, ownClosing), (true, remoteClosing)]
            : [(true, $"CQ CQ DE {remote} {remote} K"), (false, $"{remote} DE {own} {own} K"),
                (true, remoteReport), (false, BuildExchange(remote)), (true, remoteClosing), (false, ownClosing)];
        int skip = Phase switch
        {
            QsoPhase.AwaitingCallReplyConfirmation or QsoPhase.AwaitingExchange => 2,
            QsoPhase.AwaitingExchangeConfirmation or QsoPhase.AwaitingClosing => _outgoingCq ? 2 : 4,
            QsoPhase.AwaitingClosingConfirmation => _outgoingCq ? 4 : 6,
            _ => 0
        };
        if (Phase == QsoPhase.Listening && planOutgoingCq)
            turns.Insert(0, (false, $"CQ CQ DE {own} {own} K"));
        return turns.Skip(skip).ToArray();
    }

    private string BuildExchange(string remoteCallsign)
    {
        List<string> parts =
        [
            remoteCallsign,
            "DE",
            _operatorProfile.Callsign,
            "R",
            "UR",
            "RST",
            _defaultRst,
            _defaultRst
        ];
        if (_operatorProfile.Name is not null)
        {
            parts.AddRange(["NAME", _operatorProfile.Name]);
        }

        if (_operatorProfile.Qth is not null)
        {
            parts.AddRange(["QTH", _operatorProfile.Qth]);
        }

        parts.Add("BK");
        return string.Join(' ', parts);
    }

    private static bool ContainsClosingToken(string text)
    {
        return ContainsToken(text, "73") ||
            ContainsToken(text, "TU") ||
            ContainsToken(text, "SK");
    }

    public static bool HasTurnEnd(string text)
    {
        string? last = text.Trim().ToUpperInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return last is "K" or "KN" or "BK" or "SK" or "AR" or "73";
    }

    private static bool ContainsToken(string text, string expected) =>
        text.ToUpperInvariant()
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Contains(expected, StringComparer.Ordinal);

    private static string? TryGetRst(string text) => CwReport.Parse(text);

    private static bool IsShortReply(string text)
    {
        string[] words = text.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is < 2 or > 12 || !HasTurnEnd(text)) return false;
        string? report = TryGetRst(text);
        return (report is not null || ContainsClosingToken(text)) && words.All(word =>
            word is "R" or "RR" or "UR" or "RST" or "TU" or "TNX" or "73" or "K" or "KN" or "BK" or "SK" or "AR" ||
            word.Replace('N', '9') == report);
    }
}
