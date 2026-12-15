using System.Globalization;
using System.Reflection;
using System.Resources;

namespace CWCopilot.Desktop.Localization;

internal sealed record DesktopLanguageOption(string Code, string DisplayName);

internal static class DesktopLanguageCatalog
{
    public static IReadOnlyList<DesktopLanguageOption> GetAvailable()
    {
        List<CultureInfo> cultures =
        [
            CultureInfo.GetCultureInfo("en")
        ];

        string? catalogs = typeof(DesktopLanguageCatalog).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(static item => item.Key == "DesktopTranslations")?.Value;
        const string prefix = "Strings.";
        foreach (string catalog in (catalogs ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!catalog.StartsWith(prefix, StringComparison.Ordinal) ||
                !TryGetCulture(catalog[prefix.Length..], out CultureInfo culture) ||
                !HasDesktopResources(culture))
            {
                continue;
            }

            cultures.Add(culture);
        }

        IReadOnlyList<DesktopLanguageOption> discovered = cultures
            .DistinctBy(static culture => culture.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static culture => culture.EnglishName, StringComparer.OrdinalIgnoreCase)
            .Select(static culture => new DesktopLanguageOption(
                culture.Name.ToLowerInvariant(),
                UppercaseFirst(culture.NativeName)))
            .ToArray();

        return
        [
            new DesktopLanguageOption("system", UiText.Get("LanguageSystem")),
            .. discovered
        ];
    }

    private static bool HasDesktopResources(CultureInfo culture)
    {
        ResourceManager manager = new(
            "CWCopilot.Desktop.Resources.Strings",
            typeof(DesktopLanguageCatalog).Assembly);
        try
        {
            return manager.GetResourceSet(
                    culture,
                    createIfNotExists: true,
                    tryParents: false) is not null;
        }
        catch (MissingManifestResourceException)
        {
            return false;
        }
    }

    private static bool TryGetCulture(string name, out CultureInfo culture)
    {
        try
        {
            culture = CultureInfo.GetCultureInfo(name);
            return !culture.Equals(CultureInfo.InvariantCulture);
        }
        catch (CultureNotFoundException)
        {
            culture = CultureInfo.InvariantCulture;
            return false;
        }
    }

    private static string UppercaseFirst(string value) =>
        string.IsNullOrEmpty(value)
            ? value
            : char.ToUpper(value[0], CultureInfo.CurrentCulture) + value[1..];
}
