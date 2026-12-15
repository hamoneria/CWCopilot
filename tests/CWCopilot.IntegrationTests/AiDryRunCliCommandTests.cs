using CWCopilot.Cli;

namespace CWCopilot.IntegrationTests;

public sealed class AiDryRunCliCommandTests
{
    [Theory]
    [InlineData("generic")]
    [InlineData("wx")]
    [InlineData("rig")]
    public async Task RunsSyntheticScenarioWithoutNetworkOrTransmit(string scenario)
    {
        using StringWriter output = new();

        int exitCode = await AiDryRunCliCommand.RunAsync(
            ["ai", "dry-run", "--scenario", scenario, "--wpm", "20"],
            output);

        string text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains(
            "Agent, CAT, PTT, TX, and network are not used",
            text,
            StringComparison.Ordinal);
        Assert.Contains("network: False", text, StringComparison.Ordinal);
        Assert.Contains("CW policy: allowed", text, StringComparison.Ordinal);
        Assert.Contains("shared profile facts: 0", text, StringComparison.Ordinal);
        Assert.DoesNotContain("XX0TEST", text, StringComparison.Ordinal);
        Assert.DoesNotContain("XX1TEST", text, StringComparison.Ordinal);
        Assert.DoesNotContain("WX HR FINE", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsArbitraryReceivedTextOption()
    {
        using StringWriter output = new();

        int exitCode = await AiDryRunCliCommand.RunAsync(
            ["ai", "dry-run", "--received", "XX0TEST DE XX1TEST"],
            output);

        Assert.Equal(2, exitCode);
        Assert.Contains("Error: ai dry-run", output.ToString(), StringComparison.Ordinal);
    }
}
