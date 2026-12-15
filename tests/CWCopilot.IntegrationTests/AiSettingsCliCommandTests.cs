using CWCopilot.Cli;
using CWCopilot.Storage.Settings;

namespace CWCopilot.IntegrationTests;

public sealed class AiSettingsCliCommandTests
{
    [Fact]
    public async Task ShowsDisabledDefaultsWithoutCreatingFile()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-ai-cli-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "ai.json");
        using StringWriter output = new();

        int exitCode = await AiSettingsCliCommand.RunAsync(
            ["settings", "ai", "show"],
            output,
            new AiProviderSettingsStore(path));

        Assert.Equal(0, exitCode);
        Assert.Contains("AI robot enabled: False", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Shared profile fields: none", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("AI preview enabled: False", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("headless only", output.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task SavesOnlyProviderMetadataAndDisclosureAllowlist()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-ai-cli-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "ai.json");
        try
        {
            AiProviderSettingsStore store = new(path);
            using StringWriter output = new();

            int exitCode = await AiSettingsCliCommand.RunAsync(
                [
                    "settings", "ai", "set",
                    "--provider", "openai-compatible",
                    "--model", "future-model",
                    "--endpoint", "http://127.0.0.1:9999/v1",
                    "--gigachat-scope", "GIGACHAT_API_CORP",
                    "--preview", "on",
                    "--robot", "on",
                    "--history", "8",
                    "--share", "name,locator"
                ],
                output,
                store);
            AiProviderSettings settings = await store.LoadAsync();

            Assert.Equal(0, exitCode);
            Assert.True(settings.Enabled);
            Assert.Equal("openai-compatible", settings.ProviderId);
            Assert.Equal("http://127.0.0.1:9999/v1", settings.Endpoint);
            Assert.Equal("GIGACHAT_API_CORP", settings.GigaChatScope);
            Assert.True(settings.PreviewEnabled);
            Assert.True(settings.ShareName);
            Assert.True(settings.ShareLocator);
            Assert.False(settings.ShareQth);
            Assert.Equal(8, settings.MaximumHistoryTurns);
            Assert.DoesNotContain("future-model", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RejectsApiKeyValueOption()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-ai-cli-{Guid.NewGuid():N}",
            "ai.json");
        using StringWriter output = new();

        int exitCode = await AiSettingsCliCommand.RunAsync(
            ["settings", "ai", "set", "--api-key", "synthetic-secret-value"],
            output,
            new AiProviderSettingsStore(path));

        Assert.Equal(2, exitCode);
        Assert.Contains(
            "API keys are forbidden in CLI arguments",
            output.ToString(),
            StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-secret-value", output.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }
}
