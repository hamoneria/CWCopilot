using CWCopilot.AI;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.Agent;

internal sealed record StationAiContinuation(IReadOnlyList<AiConversationTurn> History, string? PendingReceivedText);

internal static class StationAiContext
{
    public static StationAiContinuation Build(StationSessionSnapshot snapshot, string ownCallsign, string? remoteCallsign, long frequencyHz,
        long boundary = 0, IReadOnlyDictionary<long, double>? tones = null, DateTimeOffset? now = null)
    {
        if (remoteCallsign is null || snapshot.QsoStartedAtUtc is not { } started ||
            !string.Equals(snapshot.RemoteCallsign, remoteCallsign, StringComparison.OrdinalIgnoreCase)) return new([], null);
        List<AiConversationTurn> history = [];
        string receiving = "";
        string? pending = null;
        StationSessionExchange? previous = null;
        foreach (StationSessionExchange item in snapshot.History)
        {
            if (item.Sequence <= boundary || !item.Confirmed || item.FrequencyHz != frequencyHz)
            {
                receiving = "";
                pending = null;
                previous = null;
                continue;
            }
            if (previous is not null && (!CwReceiveGuard.IsRecent(item.TimestampUtc, previous.TimestampUtc, CwReceiveGuard.FragmentGap) ||
                tones is not null && item.IsReceived && previous.IsReceived &&
                (!tones.TryGetValue(item.Sequence, out double current) || !tones.TryGetValue(previous.Sequence, out double last) ||
                 Math.Abs(current - last) > CwReceiveGuard.ToneToleranceHz))) receiving = "";
            previous = item;
            if (item.IsReceived)
            {
                pending = null;
                receiving = string.Join(' ', new[] { receiving, item.Text }.Where(static value => value.Length > 0));
                if (receiving.Length > 600) receiving = receiving[^600..];
                if (!StandardQsoAssistant.HasTurnEnd(receiving)) continue;
                if (item.TimestampUtc >= started && BelongsToConversation(receiving, ownCallsign, remoteCallsign)) pending = receiving;
                receiving = "";
            }
            else
            {
                receiving = "";
                if (item.TimestampUtc < started || !CqMessageParser.ContainsCallsign(item.Text, ownCallsign) ||
                    !CqMessageParser.ContainsCallsign(item.Text, remoteCallsign)) continue;
                if (pending is not null) history.Add(new(AiConversationRole.RemoteOperator, pending));
                pending = null;
                history.Add(new(AiConversationRole.LocalOperator, item.Text));
            }
        }
        if (pending is not null && (!CqMessageParser.IsOpenCq(pending) ||
            now is { } time && previous is not null && !CwReceiveGuard.IsRecent(time, previous.TimestampUtc, CwReceiveGuard.ReplyAge)))
            pending = null;
        // Неполучившая ответа реплика передаётся отдельно: её нельзя дважды добавлять в историю AI.
        return new(history.AsReadOnly(), pending);
    }

    internal static bool BelongsToConversation(string text, string own, string remote) =>
        CqMessageParser.TryGetCallingStation(text, out string? calling)
            ? string.Equals(calling, remote, StringComparison.OrdinalIgnoreCase)
            : CqMessageParser.TryGetRemoteStation(text, own, out string? answering) &&
                string.Equals(answering, remote, StringComparison.OrdinalIgnoreCase);
}
