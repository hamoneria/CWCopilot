using CWCopilot.Desktop;

namespace CWCopilot.UnitTests;

public sealed class DesktopLanguageRestartTests
{
    [Theory]
    [InlineData("en", "en", false)]
    [InlineData("EN", "en", false)]
    [InlineData("ru", "en", true)]
    [InlineData("en", "de", true)]
    [InlineData("system", "ru", true)]
    public void RestartIsRequiredOnlyWhenSavedLanguageChanges(
        string loadedLanguage,
        string selectedLanguage,
        bool expected)
    {
        Assert.Equal(
            expected,
            SettingsWindow.RequiresLanguageRestart(
                loadedLanguage,
                selectedLanguage));
    }
}
