namespace CWCopilot.Domain.Telegraphy;

public static class MorseAlphabet
{
    private static readonly Dictionary<char, string> Encodings =
        new Dictionary<char, string>
        {
            ['A'] = ".-",
            ['B'] = "-...",
            ['C'] = "-.-.",
            ['D'] = "-..",
            ['E'] = ".",
            ['F'] = "..-.",
            ['G'] = "--.",
            ['H'] = "....",
            ['I'] = "..",
            ['J'] = ".---",
            ['K'] = "-.-",
            ['L'] = ".-..",
            ['M'] = "--",
            ['N'] = "-.",
            ['O'] = "---",
            ['P'] = ".--.",
            ['Q'] = "--.-",
            ['R'] = ".-.",
            ['S'] = "...",
            ['T'] = "-",
            ['U'] = "..-",
            ['V'] = "...-",
            ['W'] = ".--",
            ['X'] = "-..-",
            ['Y'] = "-.--",
            ['Z'] = "--..",
            ['0'] = "-----",
            ['1'] = ".----",
            ['2'] = "..---",
            ['3'] = "...--",
            ['4'] = "....-",
            ['5'] = ".....",
            ['6'] = "-....",
            ['7'] = "--...",
            ['8'] = "---..",
            ['9'] = "----.",
            ['.'] = ".-.-.-",
            [','] = "--..--",
            ['?'] = "..--..",
            ['/'] = "-..-.",
            ['='] = "-...-",
            ['+'] = ".-.-.",
            ['-'] = "-....-",
            ['@'] = ".--.-."
        };

    private static readonly Dictionary<string, char> Decodings =
        Encodings.ToDictionary(static pair => pair.Value, static pair => pair.Key);

    public static bool TryEncode(char character, out string? pattern) =>
        Encodings.TryGetValue(char.ToUpperInvariant(character), out pattern);

    public static bool TryDecode(string pattern, out char character)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        return Decodings.TryGetValue(pattern, out character);
    }

    public static string EncodeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" / ", words.Select(EncodeWord));
    }

    private static string EncodeWord(string word) =>
        string.Join(' ', word.ToUpperInvariant().Select(character =>
        {
            if (!TryEncode(character, out string? pattern))
            {
                throw new ArgumentException($"Character '{character}' has no Morse encoding.", nameof(word));
            }

            return pattern;
        }));
}
