namespace CWCopilot.Cli;

internal enum CliLanguage
{
    English,
    Russian,
    German
}

internal sealed record CliLanguageSelection(
    CliLanguage Language,
    IReadOnlyList<string> Arguments)
{
    private const string EnvironmentVariable = "CWCOPILOT_LANGUAGE";

    public static CliLanguageSelection Resolve(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        List<string> remaining = [];
        string? requested = null;
        for (int index = 0; index < arguments.Count; index++)
        {
            string argument = arguments[index];
            if (argument.StartsWith("--language=", StringComparison.OrdinalIgnoreCase))
            {
                requested = argument[11..];
                continue;
            }
            if (argument.Equals("--language", StringComparison.OrdinalIgnoreCase))
            {
                if (++index >= arguments.Count)
                {
                    throw new ArgumentException(
                        "--language requires en, ru, or de.");
                }
                requested = arguments[index];
                continue;
            }
            remaining.Add(argument);
        }

        requested ??= Environment.GetEnvironmentVariable(EnvironmentVariable);
        return new CliLanguageSelection(Parse(requested), remaining);
    }

    private static CliLanguage Parse(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            null or "" or "en" or "en-us" or "en-gb" => CliLanguage.English,
            "ru" or "ru-ru" => CliLanguage.Russian,
            "de" or "de-de" => CliLanguage.German,
            _ => throw new ArgumentException(
                "Language must be en, ru, or de.")
        };
}
