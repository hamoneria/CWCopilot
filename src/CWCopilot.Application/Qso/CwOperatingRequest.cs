using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;

namespace CWCopilot.Application.Qso;

/// <summary>Запрос в уже идущей связи. Ответ не меняет фазу обмена и расходует лимит повторов.</summary>
public sealed record CwOperatingRequest(string Text, int SpeedChange)
{
    public static CwOperatingRequest? Parse(string text, OperatorProfile profile, QsoSuggestion previous, bool allowShort)
    {
        if (!StandardQsoAssistant.HasTurnEnd(text)) return null;
        string[] words = text.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string call = previous.RemoteCallsign;
        string prefix = $"{call} DE {profile.Callsign}";
        int first = 0;
        if (words.Length >= 4 && words[0] == profile.Callsign && words[1] == "DE" && words[2] == call) first = 3;
        else if (!allowShort) return null;
        string request = string.Join(' ', words[first..^1].Where(w => w != "PSE"));
        return request switch
        {
            "AGN" or "AGN?" or "RPT" or "RPT?" or "AGN AGN" => new(previous.Text, 0),
            "QRS" or "QRS AGN" or "AGN QRS" => new(previous.Text, -2),
            "QRQ" or "QRQ AGN" or "AGN QRQ" => new(previous.Text, 2),
            "CALL?" or "CALL ?" or "UR CALL?" => new($"{prefix} {profile.Callsign} K", 0),
            "NAME?" or "NAME ?" or "UR NAME?" when profile.Name is { Length: > 0 } name =>
                new($"{prefix} NAME {name} BK", 0),
            "QTH?" or "QTH ?" or "UR QTH?" when profile.Qth is { Length: > 0 } qth =>
                new($"{prefix} QTH {qth} BK", 0),
            "RST?" or "RST ?" or "UR RST?" when previous.Kind == QsoSuggestionKind.SendExchange => new(previous.Text, 0),
            // Серийный номер не задан. Никогда не выдаём рапорт за номер.
            "NR?" or "NR ?" => new($"{prefix} NO NR BK", 0),
            _ => null
        };
    }
}
