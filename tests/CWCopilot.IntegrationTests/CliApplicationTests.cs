using CWCopilot.Cli;

namespace CWCopilot.IntegrationTests;

public sealed class CliApplicationTests
{
    [Fact]
    public async Task StatusReportsSimulatorAndDisabledTx()
    {
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(["radio", "status"], output);

        Assert.Equal(0, exitCode);
        Assert.Contains("Simulated radio", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("TX capability: disabled", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidFrequencyReturnsUsageError()
    {
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            ["radio", "set-frequency", "not-a-number"],
            output);

        Assert.Equal(2, exitCode);
        Assert.Contains("Error", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "Commands:")]
    [InlineData("ru", "Команды:")]
    [InlineData("de", "Befehle:")]
    public async Task HelpUsesExplicitDeterministicLanguage(
        string language,
        string expectedHeading)
    {
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            ["--language", language, "--help"],
            output);

        Assert.Equal(0, exitCode);
        Assert.Contains(expectedHeading, output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "physical TX is not used", "Remote TX is possible only")]
    [InlineData("ru", "физический TX не используется", "Удалённый TX возможен только")]
    [InlineData("de", "physisches TX wird nicht verwendet", "Entferntes TX ist nur")]
    public async Task HelpSeparatesLocalDiagnosticsFromAgentRobotTransmission(
        string language,
        string localDiagnosticSafety,
        string remoteSafety)
    {
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            ["--language", language, "--help"],
            output);

        string help = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains(localDiagnosticSafety, help, StringComparison.Ordinal);
        Assert.Contains(remoteSafety, help, StringComparison.Ordinal);
        Assert.Contains("agent robot send-test --frequency-hz <Hz>", help, StringComparison.Ordinal);
        Assert.Contains("agent robot qso --frequency-hz <Hz>", help, StringComparison.Ordinal);
        Assert.Contains("agent robot cq --frequency-hz <Hz>", help, StringComparison.Ordinal);
        Assert.Contains("agent robot ai --frequency-hz <Hz>", help, StringComparison.Ordinal);
        Assert.Contains("--confirm QSO_ROBOT_TX_ARM", help, StringComparison.Ordinal);
        Assert.Contains("--confirm AI_ROBOT_TX_AUTHORIZED", help, StringComparison.Ordinal);
        Assert.Contains("watchdog", help, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("STOP", help, StringComparison.Ordinal);
        Assert.DoesNotContain("Transmission is disabled.", help, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Передача отключена.", help, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Senden ist deaktiviert.", help, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DefaultLanguageIsEnglishRegardlessOfCurrentCulture()
    {
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(["--help"], output);

        Assert.Equal(0, exitCode);
        Assert.Contains("Commands:", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Команды:", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidLanguageFailsBeforeExecutingCommand()
    {
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            ["--language", "xx", "--help"],
            output);

        Assert.Equal(2, exitCode);
        Assert.Contains(
            "Language must be en, ru, or de.",
            output.ToString(),
            StringComparison.Ordinal);
    }
}
