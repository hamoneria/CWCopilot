using CWCopilot.Cli;
using CWCopilot.Domain.Operators;

namespace CWCopilot.IntegrationTests;

public sealed class QsoRobotCliCommandTests
{
    private static readonly DateTimeOffset StartedAtUtc =
        new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RunsCompleteMetadataOnlyScenarioWithoutAgent()
    {
        string[] args =
        [
            "robot",
            "qso-dry-run",
            "--frequency-hz",
            "14060000",
            "--received",
            "CQ DE XX1TEST K",
            "--received",
            "XX0TEST DE XX1TEST UR RST 579 BK",
            "--received",
            "XX0TEST DE XX1TEST TU 73 SK"
        ];
        using StringWriter output = new();

        int exitCode = await QsoRobotCliCommand.RunAsync(
            args,
            output,
            new OperatorProfile("XX0TEST", "TESTOP", "TESTVILLE"),
            StartedAtUtc);

        string text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("Final phase: Completed", text, StringComparison.Ordinal);
        Assert.Contains(
            "Agent, CAT, PTT, and TX are not used",
            text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("XX0TEST", text, StringComparison.Ordinal);
        Assert.DoesNotContain("XX1TEST", text, StringComparison.Ordinal);
        Assert.DoesNotContain("RST 579", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnsafeFrequencyReturnsPolicyRejectionWithoutTransmitCapability()
    {
        string[] args =
        [
            "robot",
            "qso-dry-run",
            "--frequency-hz",
            "144550000",
            "--received",
            "CQ DE XX1TEST K"
        ];
        using StringWriter output = new();

        int exitCode = await QsoRobotCliCommand.RunAsync(
            args,
            output,
            new OperatorProfile("XX0TEST"),
            StartedAtUtc);

        Assert.Equal(4, exitCode);
        Assert.Contains("frequency_outside_cw_segment", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingReceivedTextShowsUsage()
    {
        using StringWriter output = new();

        int exitCode = await QsoRobotCliCommand.RunAsync(
            ["robot", "qso-dry-run", "--frequency-hz", "14060000"],
            output,
            new OperatorProfile("XX0TEST"),
            StartedAtUtc);

        Assert.Equal(2, exitCode);
        Assert.Contains(
            "Error: robot qso-dry-run",
            output.ToString(),
            StringComparison.Ordinal);
    }
}
