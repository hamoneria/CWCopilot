using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.UnitTests;

[Collection(DesktopLocalizationTestGroup.Name)]
public sealed class LocalizationResourceTests
{
    [Fact]
    public void LanguagePickerIncludesAllBundledTranslationsExactlyOnce()
    {
        IReadOnlyList<DesktopLanguageOption> options = DesktopLanguageCatalog.GetAvailable();
        Assert.Equal("system", options[0].Code);
        foreach (string code in new[] { "en", "ru", "de" })
            Assert.Single(options, option => option.Code == code);
    }

    [Fact]
    public void EnglishRussianAndGermanHaveIdenticalKeys()
    {
        ResourceManager manager = new(
            "CWCopilot.Desktop.Resources.Strings",
            typeof(MainWindow).Assembly);

        string[] english = Keys(manager, CultureInfo.InvariantCulture);
        string[] russian = Keys(manager, CultureInfo.GetCultureInfo("ru"));
        string[] german = Keys(manager, CultureInfo.GetCultureInfo("de"));

        Assert.NotEmpty(english);
        Assert.Equal(english, russian);
        Assert.Equal(english, german);
    }

    [Fact]
    public void ResourceKeysAreSemanticAndNonRussianResourcesContainNoCyrillic()
    {
        ResourceManager manager = new(
            "CWCopilot.Desktop.Resources.Strings",
            typeof(MainWindow).Assembly);
        ResourceSet english = manager.GetResourceSet(
            CultureInfo.InvariantCulture,
            createIfNotExists: true,
            tryParents: false)!;
        ResourceSet german = manager.GetResourceSet(
            CultureInfo.GetCultureInfo("de"),
            createIfNotExists: true,
            tryParents: false)!;
        List<string> invalidKeys = [];
        List<string> untranslatedNeutral = [];
        List<string> untranslatedGerman = [];

        foreach (DictionaryEntry entry in english)
        {
            string key = (string)entry.Key;
            if (Regex.IsMatch(key, "[А-Яа-яЁё]"))
            {
                invalidKeys.Add(key);
            }

            string englishValue = (string)entry.Value!;
            string germanValue = Assert.IsType<string>(german.GetObject(key));
            if (Regex.IsMatch(englishValue, "[А-Яа-яЁё]"))
            {
                untranslatedNeutral.Add(key);
            }
            if (Regex.IsMatch(germanValue, "[А-Яа-яЁё]"))
            {
                untranslatedGerman.Add(key);
            }
        }

        Assert.True(
            invalidKeys.Count == 0,
            "Resource names must be semantic ASCII keys:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, invalidKeys));
        Assert.True(
            untranslatedNeutral.Count == 0,
            "Neutral resources contain Cyrillic text:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, untranslatedNeutral));
        Assert.True(
            untranslatedGerman.Count == 0,
            "German resources contain Cyrillic text:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, untranslatedGerman));
    }

    [Fact]
    public void DesktopProductionTextUsesTheRussianResourceCatalog()
    {
        string desktopDirectory = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "CWCopilot.Desktop");
        string russianResource = Path.GetFullPath(
            Path.Combine(desktopDirectory, "Resources", "Strings.ru.resx"));
        string[] extensions = [".cs", ".xaml", ".resx"];
        List<string> violations = [];

        foreach (string file in Directory.EnumerateFiles(
                     desktopDirectory,
                     "*",
                     SearchOption.AllDirectories))
        {
            if (file.Contains(
                    $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase) ||
                file.Contains(
                    $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(
                    Path.GetFullPath(file),
                    russianResource,
                    StringComparison.OrdinalIgnoreCase) ||
                !extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            int lineNumber = 0;
            foreach (string line in File.ReadLines(file))
            {
                lineNumber++;
                // Комментарии для разработчиков пишутся по-русски и не являются строками интерфейса.
                if (!line.TrimStart().StartsWith("//", StringComparison.Ordinal) &&
                    Regex.IsMatch(line, "[А-Яа-яЁё]"))
                {
                    violations.Add(
                        $"{Path.GetRelativePath(desktopDirectory, file)}:{lineNumber}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "User-facing Russian text belongs in Strings.ru.resx:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ru")]
    [InlineData("de")]
    public void EveryCwSpeedAndRhythmDescriptionUsesSemanticResources(
        string cultureName)
    {
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
            UiText.UseCurrentCultureForTests();

            foreach (int wpm in new[] { 5, 7, 8, 10, 11, 15, 16, 20, 21, 25, 26, 29, 30, 48 })
            {
                string speed = UiText.DescribeCwSpeed(wpm);
                string humanized = UiText.Format(
                    "HumanKeyingDescription",
                    UiText.DescribeCwHumanization(wpm));
                string even = UiText.Get("EvenRhythmDescription");

                Assert.NotEmpty(speed);
                Assert.NotEmpty(humanized);
                Assert.NotEmpty(even);
                if (cultureName is "en" or "de")
                {
                    Assert.DoesNotMatch("[А-Яа-яЁё]", speed);
                    Assert.DoesNotMatch("[А-Яа-яЁё]", humanized);
                    Assert.DoesNotMatch("[А-Яа-яЁё]", even);
                }
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previousCulture;
            UiText.UseCurrentCultureForTests();
        }
    }

    [Fact]
    public void TranslationsPreserveFormatPlaceholders()
    {
        ResourceManager manager = new(
            "CWCopilot.Desktop.Resources.Strings",
            typeof(MainWindow).Assembly);
        ResourceSet source = manager.GetResourceSet(
            CultureInfo.InvariantCulture,
            createIfNotExists: true,
            tryParents: false)!;
        foreach (string cultureName in new[] { "ru", "de" })
        {
            ResourceSet translated = manager.GetResourceSet(
                CultureInfo.GetCultureInfo(cultureName),
                createIfNotExists: true,
                tryParents: false)!;
            foreach (DictionaryEntry entry in source)
            {
                string key = (string)entry.Key;
                object? translatedValue = translated.GetObject(key);
                if (translatedValue is not null)
                {
                    Assert.Equal(
                        Placeholders((string)entry.Value!),
                        Placeholders((string)translatedValue));
                }
            }
        }
    }

    [Fact]
    public void AgentEventUsesStableLocalizedDescriptionOutsideRussianUi()
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de");
            AgentEvent agentEvent = new(
                1,
                DateTimeOffset.UtcNow,
                AgentEventType.StopRequested,
                "Синтетическое подробное сообщение.",
                1,
                Code: AgentEventCodes.For(AgentEventType.StopRequested));

            string actual = UiText.DescribeAgentEvent(agentEvent);

            Assert.Contains("STOP", actual, StringComparison.Ordinal);
            Assert.DoesNotContain("Синтетическое", actual, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void SimulationLifecycleEventsUseSelectedDesktopLanguage(
        string cultureName)
    {
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        CultureInfo? previousDefaultUi =
            CultureInfo.DefaultThreadCurrentUICulture;
        CultureInfo? previousDefaultCulture =
            CultureInfo.DefaultThreadCurrentCulture;
        try
        {
            UiText.ApplyLanguage(cultureName);
            (string Code, string ResourceKey)[] cases =
            [
                (
                    AgentEventCodes.SimulationRxStarted,
                    "EventSimulationRxStarted"),
                (
                    AgentEventCodes.SimulationRxCompleted,
                    "EventSimulationRxCompleted"),
                (
                    AgentEventCodes.SimulationRxCancelled,
                    "EventSimulationRxCancelled"),
                (
                    AgentEventCodes.SimulationRxDecoded,
                    "EventSimulationRxDecoded")
            ];

            foreach ((string code, string resourceKey) in cases)
            {
                AgentEvent agentEvent = new(
                    1,
                    DateTimeOffset.UnixEpoch,
                    AgentEventType.StatusChanged,
                    "backend-only-message",
                    1,
                    Code: code);

                Assert.Equal(
                    UiText.Get(resourceKey),
                    UiText.DescribeAgentEvent(agentEvent));
            }
        }
        finally
        {
            UiText.UseCurrentCultureForTests();
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.DefaultThreadCurrentUICulture = previousDefaultUi;
            CultureInfo.DefaultThreadCurrentCulture = previousDefaultCulture;
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryStaticVisibleXamlStringIsLocalized(string cultureName)
    {
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
            string desktopDirectory = Path.Combine(
                FindRepositoryRoot(),
                "src",
                "CWCopilot.Desktop");
            List<string> missing = [];
            foreach (string file in Directory.EnumerateFiles(
                         desktopDirectory,
                         "*.xaml",
                         SearchOption.TopDirectoryOnly))
            {
                string xaml = File.ReadAllText(file);
                foreach (Match match in Regex.Matches(
                             xaml,
                             "(?:Text|Content|Header|Title)=\"([^\"]*[А-Яа-яЁё][^\"]*)\""))
                {
                    string source = match.Groups[1].Value;
                    string translated = UiLocalizer.Translate(source);
                    if (Regex.IsMatch(translated, "[А-Яа-яЁё]"))
                    {
                        missing.Add($"{Path.GetFileName(file)}: {source}");
                    }
                }
            }

            Assert.True(
                missing.Count == 0,
                "Visible XAML strings missing localization:" +
                Environment.NewLine +
                string.Join(Environment.NewLine, missing));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryStaticVisibleCSharpStringIsLocalized(string cultureName)
    {
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
            string desktopDirectory = Path.Combine(
                FindRepositoryRoot(),
                "src",
                "CWCopilot.Desktop");
            Regex[] visibleSinkPatterns =
            [
                new(
                    @"(?:\bText|\bContent|\bHeader|\bTitle)\s*=\s*" +
                    "\"([^\"\\r\\n]*[А-Яа-яЁё][^\"\\r\\n]*)\"",
                    RegexOptions.CultureInvariant),
                new(
                    @"(?:CreateLabel|Heading|Button|Field|SetStatus)\s*\(\s*" +
                    "\"([^\"\\r\\n]*[А-Яа-яЁё][^\"\\r\\n]*)\"",
                    RegexOptions.CultureInvariant),
                new(
                    @"(?:AddTimeline|SetDisplayField)\s*\(\s*" +
                    "\"([^\"\\r\\n]*[А-Яа-яЁё][^\"\\r\\n]*)\"",
                    RegexOptions.CultureInvariant)
            ];
            List<string> missing = [];
            List<string> unsafeProgress = [];
            foreach (string file in Directory.EnumerateFiles(
                         desktopDirectory,
                         "*.cs",
                         SearchOption.AllDirectories))
            {
                string sourceText = File.ReadAllText(file);
                foreach (Regex pattern in visibleSinkPatterns)
                {
                    foreach (Match match in pattern.Matches(sourceText))
                    {
                        string source = match.Groups[1].Value;
                        string translated = UiLocalizer.Translate(source);
                        if (Regex.IsMatch(translated, "[А-Яа-яЁё]"))
                        {
                            missing.Add(
                                $"{Path.GetRelativePath(desktopDirectory, file)}: {source}");
                        }
                    }
                }

                foreach (Match match in Regex.Matches(
                             sourceText,
                             @"(?:progress\?*\.Report|\.SetStatus)\s*\(\s*" +
                             "\"([^\"\\r\\n]*[А-Яа-яЁё][^\"\\r\\n]*)\"",
                             RegexOptions.CultureInvariant))
                {
                    unsafeProgress.Add(
                        $"{Path.GetRelativePath(desktopDirectory, file)}: " +
                        match.Groups[1].Value);
                }
            }

            Assert.True(
                missing.Count == 0,
                "Visible C# strings missing localization:" +
                Environment.NewLine +
                string.Join(Environment.NewLine, missing.Distinct()));
            Assert.True(
                unsafeProgress.Count == 0,
                "Startup/progress UI must use UiText instead of raw Cyrillic:" +
                Environment.NewLine +
                string.Join(Environment.NewLine, unsafeProgress.Distinct()));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    private static string[] Keys(ResourceManager manager, CultureInfo culture) =>
        manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>()
            .Select(static entry => (string)entry.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string[] Placeholders(string value) =>
        Regex.Matches(value, @"\{(\d+)(?:,[^}:]+)?(?::[^}]*)?\}")
            .Select(static match => match.Groups[1].Value)
            .Order(StringComparer.Ordinal)
            .ToArray();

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
}
