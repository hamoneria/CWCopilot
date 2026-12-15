using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class DesktopLanguageSettingsStoreTests
{
    [Theory]
    [InlineData("{broken")]
    [InlineData("{\"Language\":\"invalid language!\"}")]
    [InlineData("{\"Language\":null}")]
    public async Task DamagedLanguagePreferenceDoesNotPreventStartupOrOverwriteTheFile(string contents)
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "language.json");
            await File.WriteAllTextAsync(path, contents);
            Assert.Equal("system", (await new DesktopLanguageSettingsStore(path).LoadAsync()).Language);
            Assert.Equal(contents, await File.ReadAllTextAsync(path));
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public async Task SaveAsyncCreatesReadableLanguageFile()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "language.json");
            DesktopLanguageSettingsStore store = new(path);

            await store.SaveAsync(new DesktopLanguageSettings("en"));

            DesktopLanguageSettings loaded = await store.LoadAsync();
            Assert.Equal("en", loaded.Language);
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SaveAsyncAtomicallyOverwritesExistingLanguage()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "language.json");
            DesktopLanguageSettingsStore store = new(path);
            await store.SaveAsync(new DesktopLanguageSettings("ru"));

            await store.SaveAsync(new DesktopLanguageSettings("en"));

            DesktopLanguageSettings loaded = await store.LoadAsync();
            Assert.Equal("en", loaded.Language);
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-language-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
