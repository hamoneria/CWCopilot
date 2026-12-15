using System.Globalization;

namespace CWCopilot.Storage.Settings;

public sealed record DesktopLanguageSettings(string Language = "system")
{
    public static DesktopLanguageSettings Validate(DesktopLanguageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string language = (settings.Language ?? "system").Trim().ToLowerInvariant();
        if (language == "system")
        {
            return settings with { Language = language };
        }

        if (language.Length is < 2 or > 35 ||
            language.Any(static character =>
                !char.IsAsciiLetterOrDigit(character) && character != '-'))
        {
            throw new InvalidDataException("Unsupported desktop language.");
        }

        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(language);
            if (culture.Equals(CultureInfo.InvariantCulture))
            {
                throw new InvalidDataException("Unsupported desktop language.");
            }

            return settings with { Language = culture.Name.ToLowerInvariant() };
        }
        catch (CultureNotFoundException exception)
        {
            throw new InvalidDataException("Unsupported desktop language.", exception);
        }
    }
}
