using System.Text.RegularExpressions;

namespace CWCopilot.UnitTests;

public sealed partial class WebLocalizationTests
{
    [Fact]
    public void WebCatalogsHaveIdenticalSemanticKeys()
    {
        string catalog = File.ReadAllText(Path.Combine(WebRoot(), "locales.js"));
        string[] english = CatalogKeys(catalog, "en", "de");
        string[] german = CatalogKeys(catalog, "de", "ru");
        string[] russian = CatalogKeys(catalog, "ru", null);

        Assert.NotEmpty(english);
        Assert.Equal(english, german);
        Assert.Equal(english, russian);
        Assert.DoesNotMatch(Cyrillic(), CatalogBody(catalog, "en", "de"));
        Assert.DoesNotMatch(Cyrillic(), CatalogBody(catalog, "de", "ru"));
    }

    [Fact]
    public void WebMarkupAndScriptReferenceKnownLocalizationKeys()
    {
        string webRoot = WebRoot();
        string catalog = File.ReadAllText(Path.Combine(webRoot, "locales.js"));
        HashSet<string> keys = CatalogKeys(catalog, "en", "de")
            .ToHashSet(StringComparer.Ordinal);
        string index = File.ReadAllText(Path.Combine(webRoot, "index.html"));
        string app = File.ReadAllText(Path.Combine(webRoot, "app.js"));
        string[] references = DataKey().Matches(index)
            .Concat(TextKey().Matches(app))
            .Select(static match => match.Groups["key"].Value)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.All(references, key => Assert.Contains(key, keys));
        Assert.Contains("qso_Listening", keys);
        Assert.Contains("qso_Completed", keys);
    }

    [Fact]
    public void WebProductionSourceContainsNoCyrillicOutsideRussianCatalog()
    {
        string webDirectory = Directory.GetParent(WebRoot())!.FullName;
        string russianCatalog = Path.GetFullPath(Path.Combine(WebRoot(), "locales.js"));
        List<string> violations = [];

        foreach (string file in Directory.EnumerateFiles(
                     webDirectory,
                     "*",
                     SearchOption.AllDirectories))
        {
            if (file.Contains(
                    $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase) ||
                file.Contains(
                    $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFullPath(file), russianCatalog, StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(file) is not (".cs" or ".js" or ".html"))
            {
                continue;
            }

            int lineNumber = 0;
            foreach (string line in File.ReadLines(file))
            {
                lineNumber++;
                if (!line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Cyrillic().IsMatch(line))
                {
                    violations.Add(
                        $"{Path.GetRelativePath(webDirectory, file)}:{lineNumber}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Cyrillic is allowed only in the Russian web catalog:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void LegacyWebEntryOpensTheStationPanelWhichUsesTheSharedSessionApi()
    {
        string webDirectory = Directory.GetParent(WebRoot())!.FullName;
        string program = File.ReadAllText(Path.Combine(webDirectory, "Program.cs"));
        string panel = Path.Combine(FindRepositoryRoot(), "src", "CWCopilot.Agent", "OperatorWeb");
        string script = File.ReadAllText(Path.Combine(panel, "app.js"));
        string markup = File.ReadAllText(Path.Combine(panel, "index.html"));

        Assert.Contains("new(options.AgentUri, \"operator/\")", program, StringComparison.Ordinal);
        Assert.Contains("Results.Redirect(operatorPanel.AbsoluteUri)", program, StringComparison.Ordinal);
        Assert.Contains("client.call(\"session/start\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/simulation", program, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/api/simulation", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SimulationWindow", markup, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("id=\"stationName\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"stage\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"timeline\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"countdown\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WebControlsHaveResponsiveAndAccessibleInteractionStates()
    {
        string css = File.ReadAllText(Path.Combine(WebRoot(), "app.css"));
        string markup = File.ReadAllText(Path.Combine(WebRoot(), "index.html"));

        Assert.Contains("button:focus-visible", css, StringComparison.Ordinal);
        Assert.Contains("button:hover:not(:disabled)", css, StringComparison.Ordinal);
        Assert.Contains("button:active:not(:disabled)", css, StringComparison.Ordinal);
        Assert.Contains(".secondary:active:not(:disabled)", css, StringComparison.Ordinal);
        Assert.Contains(".danger:active:not(:disabled)", css, StringComparison.Ordinal);
        Assert.Contains("button:disabled", css, StringComparison.Ordinal);
        Assert.Contains("cursor:not-allowed", css, StringComparison.Ordinal);
        Assert.Contains("@media(max-width:1050px)", css, StringComparison.Ordinal);
        Assert.Contains("@media(max-width:700px)", css, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap:anywhere", css, StringComparison.Ordinal);
        Assert.Contains("@media(forced-colors:active)", css, StringComparison.Ordinal);
        Assert.Contains("@media(prefers-reduced-motion:reduce)", css, StringComparison.Ordinal);
        Assert.Contains("min-height:44px", css, StringComparison.Ordinal);
        Assert.Contains("aria-live=\"polite\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"status\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void LongestSupportedTranslationsCanWrapInsteadOfHidingControls()
    {
        string catalog = File.ReadAllText(Path.Combine(WebRoot(), "locales.js"));
        string css = File.ReadAllText(Path.Combine(WebRoot(), "app.css"));
        string[] languages = ["en", "de", "ru"];
        int longestTranslation = languages
            .SelectMany((language, index) => Key()
                .Matches(CatalogBody(
                    catalog,
                    language,
                    index + 1 < languages.Length ? languages[index + 1] : null))
                .Select(static match => match.Groups["key"].Value)
                .Select(key => TranslationValue(key)
                    .Match(CatalogBody(
                        catalog,
                        language,
                        index + 1 < languages.Length ? languages[index + 1] : null))
                    .Groups["value"].Value.Length))
            .DefaultIfEmpty()
            .Max();

        Assert.True(longestTranslation > 80);
        Assert.Contains("flex-wrap:wrap", css, StringComparison.Ordinal);
        Assert.Contains("minmax(0,1fr)", css, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap:anywhere", css, StringComparison.Ordinal);
    }

    [Fact]
    public void PrimaryActionsRemainDistinctAtSupportedDesktopViewports()
    {
        string css = File.ReadAllText(Path.Combine(WebRoot(), "app.css"));
        string markup = File.ReadAllText(Path.Combine(WebRoot(), "index.html"));

        Assert.Contains("id=\"take\"", markup, StringComparison.Ordinal);
        Assert.Contains("class=\"danger\" id=\"stop\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"rx-start\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"robot-start\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"tx-send\"", markup, StringComparison.Ordinal);
        Assert.Contains("grid-template-columns:auto minmax(180px,1fr) auto", css);
        Assert.Contains("@media(max-width:1050px)", css);
        Assert.Contains(".app-header nav{grid-column:1/-1", css);
        Assert.Contains(".app-header nav button{flex:1 1 auto}", css);
        Assert.Contains("@media(max-width:700px)", css);
    }

    [Theory]
    [InlineData("#ffffff", "#b72f3e", 4.5)]
    [InlineData("#ffffff", "#273746", 4.5)]
    [InlineData("#91a0a9", "#25313a", 4.5)]
    public void ButtonPaletteMeetsNormalTextContrast(
        string foreground,
        string background,
        double minimumRatio)
    {
        string css = File.ReadAllText(Path.Combine(WebRoot(), "app.css"));

        Assert.Contains(foreground, css, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(background, css, StringComparison.OrdinalIgnoreCase);
        Assert.True(
            ContrastRatio(foreground, background) >= minimumRatio,
            $"{foreground} on {background} does not meet {minimumRatio:0.0}:1.");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void PressedButtonStatesRemainVisibleForEverySupportedLanguage(
        string language)
    {
        string catalog = File.ReadAllText(Path.Combine(WebRoot(), "locales.js"));
        string css = File.ReadAllText(Path.Combine(WebRoot(), "app.css"));
        string? nextLanguage = language switch
        {
            "en" => "de",
            "de" => "ru",
            _ => null
        };

        Assert.NotEmpty(CatalogBody(catalog, language, nextLanguage));
        Assert.Contains(
            "button:active:not(:disabled){background:#8f1f2e",
            css,
            StringComparison.Ordinal);
        Assert.Contains(
            ".secondary:active:not(:disabled){background:#182732}",
            css,
            StringComparison.Ordinal);
        Assert.Contains(
            ".danger:active:not(:disabled){background:#741522;border-color:#ff8e9a}",
            css,
            StringComparison.Ordinal);
        Assert.Contains(
            "button:active:not(:disabled){background:Highlight;color:HighlightText",
            css,
            StringComparison.Ordinal);
        Assert.True(ContrastRatio("#ffffff", "#8f1f2e") >= 4.5);
        Assert.True(ContrastRatio("#ffffff", "#182732") >= 4.5);
        Assert.True(ContrastRatio("#ffffff", "#741522") >= 4.5);
    }

    private static string[] CatalogKeys(string catalog, string language, string? nextLanguage)
    {
        return Key().Matches(CatalogBody(catalog, language, nextLanguage))
            .Select(static match => match.Groups["key"].Value)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static string CatalogBody(string catalog, string language, string? nextLanguage)
    {
        string start = $"  {language}:{{";
        int startIndex = catalog.IndexOf(start, StringComparison.Ordinal);
        Assert.True(startIndex >= 0, $"Catalog '{language}' was not found.");
        startIndex += start.Length;
        int endIndex = nextLanguage is null
            ? catalog.LastIndexOf("\n  }", StringComparison.Ordinal)
            : catalog.IndexOf($"\n  }},\n  {nextLanguage}:{{", startIndex, StringComparison.Ordinal);
        Assert.True(endIndex > startIndex, $"Catalog '{language}' is malformed.");
        return catalog[startIndex..endIndex];
    }

    private static string WebRoot() => Path.Combine(
        FindRepositoryRoot(),
        "src",
        "CWCopilot.Web",
        "wwwroot");

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "CWCopilot.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("CWCopilot repository root was not found.");
    }

    private static Regex TranslationValue(string key) => new(
        $@"(?:^|,)\s*{Regex.Escape(key)}:'(?<value>(?:\\'|[^'])*)'",
        RegexOptions.Multiline);

    private static double ContrastRatio(string first, string second)
    {
        double lighter = Math.Max(RelativeLuminance(first), RelativeLuminance(second));
        double darker = Math.Min(RelativeLuminance(first), RelativeLuminance(second));
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(string color)
    {
        int packed = Convert.ToInt32(color[1..], 16);
        double[] channels =
        [
            ((packed >> 16) & 0xff) / 255d,
            ((packed >> 8) & 0xff) / 255d,
            (packed & 0xff) / 255d
        ];
        for (int index = 0; index < channels.Length; index++)
        {
            double channel = channels[index];
            channels[index] = channel <= 0.04045
                ? channel / 12.92
                : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * channels[0]) +
            (0.7152 * channels[1]) +
            (0.0722 * channels[2]);
    }

    [GeneratedRegex("[А-Яа-яЁё]")]
    private static partial Regex Cyrillic();

    [GeneratedRegex(@"(?:^|,)\s*(?<key>[A-Za-z][A-Za-z0-9_]*):", RegexOptions.Multiline)]
    private static partial Regex Key();

    [GeneratedRegex(@"data-i18n=""(?<key>[^""]+)""")]
    private static partial Regex DataKey();

    [GeneratedRegex(@"\bt\(['""](?<key>[^'""]+)['""]")]
    private static partial Regex TextKey();
}
