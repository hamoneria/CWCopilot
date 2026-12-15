using System.Text;

namespace CWCopilot.Domain.Telegraphy;

public static class MorseTimingDecoder
{
    public static string Decode(
        IReadOnlyList<MorseKeyingEvent> events,
        TimeSpan unitDuration)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(unitDuration, TimeSpan.Zero);

        StringBuilder text = new();
        StringBuilder symbol = new();
        double unitSeconds = unitDuration.TotalSeconds;
        foreach (MorseKeyingEvent keyingEvent in events)
        {
            double units = keyingEvent.Duration.TotalSeconds / unitSeconds;
            if (keyingEvent.IsKeyDown)
            {
                symbol.Append(units < 2 ? '.' : '-');
                continue;
            }

            if (units < 2)
            {
                continue;
            }

            FlushSymbol(symbol, text);
            if (units >= 5 && text.Length > 0 && text[^1] != ' ')
            {
                text.Append(' ');
            }
        }

        FlushSymbol(symbol, text);
        return text.ToString().Trim();
    }

    private static void FlushSymbol(StringBuilder symbol, StringBuilder text)
    {
        if (symbol.Length == 0)
        {
            return;
        }

        text.Append(MorseAlphabet.TryDecode(symbol.ToString(), out char character) ? character : '?');
        symbol.Clear();
    }
}
