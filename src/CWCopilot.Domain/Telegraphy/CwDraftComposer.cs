namespace CWCopilot.Domain.Telegraphy;

public static class CwDraftComposer
{
    private static readonly string[] Russian =
        ["A", "B", "V", "G", "D", "E", "ZH", "Z", "I", "Y", "K", "L", "M", "N", "O", "P",
         "R", "S", "T", "U", "F", "KH", "TS", "CH", "SH", "SHCH", "", "Y", "", "E", "YU", "YA"];

    public static string Transliterate(string text) => string.Concat(text.ToUpperInvariant().Select(c => c switch
    {
        'Ё' => "YO",
        >= 'А' and <= 'Я' => Russian[c - 'А'],
        _ => c.ToString()
    }));

    public static IReadOnlyList<string> Split(string text, int speed, bool humanized, int maxLength, TimeSpan maxDuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        List<string> parts = [];
        string part = "";
        TimeSpan duration = TimeSpan.Zero;
        int slowest = humanized ? HumanizedCwKeyingPlanner.SlowestSpeed(speed) : speed;
        TimeSpan gap = humanized ? HumanizedCwKeyingPlanner.MaximumPause(speed)
            : TimeSpan.FromMilliseconds(1200d / speed) * 7;
        foreach (string word in text.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, word.Length);
            TimeSpan cost = MorseKeyingEncoder.Encode(word, slowest).TotalDuration;
            // Позывные и отдельные слова не разрываем даже у границы лимита.
            ArgumentOutOfRangeException.ThrowIfLessThan(maxDuration, cost);
            if (part.Length > 0 && (part.Length + 1 + word.Length > maxLength || duration + gap + cost > maxDuration))
            {
                parts.Add(part);
                part = "";
                duration = TimeSpan.Zero;
            }
            if (part.Length > 0)
            {
                part += " ";
                duration += gap;
            }
            part += word;
            duration += cost;
        }
        if (part.Length > 0) parts.Add(part);
        return parts;
    }
}
