namespace CWCopilot.Domain.Telegraphy;

public static class MorseKeyingEncoder
{
    public const int MinimumWordsPerMinute = 5;
    public const int MaximumWordsPerMinute = 60;

    public static MorseKeyingPlan Encode(string text, int wordsPerMinute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (wordsPerMinute is < MinimumWordsPerMinute or > MaximumWordsPerMinute)
        {
            throw new ArgumentOutOfRangeException(
                nameof(wordsPerMinute),
                wordsPerMinute,
                $"Speed must be between {MinimumWordsPerMinute} and {MaximumWordsPerMinute} WPM.");
        }

        string[] words = text.ToUpperInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        TimeSpan unit = TimeSpan.FromMilliseconds(1200d / wordsPerMinute);
        List<MorseKeyingEvent> events = [];
        for (int wordIndex = 0; wordIndex < words.Length; wordIndex++)
        {
            string word = words[wordIndex];
            for (int characterIndex = 0; characterIndex < word.Length; characterIndex++)
            {
                if (!MorseAlphabet.TryEncode(word[characterIndex], out string? pattern))
                {
                    throw new ArgumentException(
                        $"Character '{word[characterIndex]}' has no Morse encoding.",
                        nameof(text));
                }

                string morsePattern = pattern!;
                for (int symbolIndex = 0; symbolIndex < morsePattern.Length; symbolIndex++)
                {
                    AddEvent(events, isKeyDown: true, unit * (morsePattern[symbolIndex] == '.' ? 1 : 3));
                    if (symbolIndex < morsePattern.Length - 1)
                    {
                        AddEvent(events, isKeyDown: false, unit);
                    }
                }

                if (characterIndex < word.Length - 1)
                {
                    AddEvent(events, isKeyDown: false, unit * 3);
                }
            }

            if (wordIndex < words.Length - 1)
            {
                AddEvent(events, isKeyDown: false, unit * 7);
            }
        }

        return new MorseKeyingPlan(
            string.Join(' ', words),
            wordsPerMinute,
            unit,
            events.AsReadOnly());
    }

    private static void AddEvent(
        List<MorseKeyingEvent> events,
        bool isKeyDown,
        TimeSpan duration) =>
        events.Add(new MorseKeyingEvent(isKeyDown, duration));
}
