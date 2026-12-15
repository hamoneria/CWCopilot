using System.Globalization;
using CWCopilot.AI;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;

namespace CWCopilot.Cli;

public static class AiDryRunCliCommand
{
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args.Count < 2 ||
            !args[0].Equals("ai", StringComparison.OrdinalIgnoreCase) ||
            !args[1].Equals("dry-run", StringComparison.OrdinalIgnoreCase))
        {
            return await WriteUsageErrorAsync(output).ConfigureAwait(false);
        }

        string scenario = "generic";
        int wordsPerMinute = 20;
        for (int index = 2; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                return await WriteUsageErrorAsync(output).ConfigureAwait(false);
            }

            if (args[index].Equals("--scenario", StringComparison.OrdinalIgnoreCase))
            {
                scenario = args[index + 1].Trim().ToLowerInvariant();
                if (scenario is not ("generic" or "wx" or "rig"))
                {
                    return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                }
            }
            else if (args[index].Equals("--wpm", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(
                        args[index + 1],
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out wordsPerMinute) ||
                    wordsPerMinute is < AgentProtocol.MinimumCwWordsPerMinute or
                        > AgentProtocol.MaximumCwWordsPerMinute)
                {
                    return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                }
            }
            else
            {
                return await WriteUsageErrorAsync(output).ConfigureAwait(false);
            }
        }

        string received = scenario switch
        {
            "wx" => "XX0TEST DE XX1TEST WX IS FINE BK",
            "rig" => "XX0TEST DE XX1TEST RIG HR TEST BK",
            _ => "XX0TEST DE XX1TEST TNX FER QSO BK"
        };
        OfflineDeterministicAiProvider provider = new();
        AiRobotSession session = new(
            new OperatorProfile(
                "XX0TEST",
                "TESTOP",
                "TESTVILLE",
                "AA00AA",
                "TESTLAND",
                "TESTCITY"),
            "XX1TEST",
            provider);

        AiRobotStepResult result = await session.ProcessReceivedAsync(
                received,
                wordsPerMinute,
                cancellationToken)
            .ConfigureAwait(false);
        AiRobotAuditEvent audit = result.Audit;

        await output.WriteLineAsync("AI dry-run: Agent, CAT, PTT, TX, and network are not used.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"Provider: {audit.ProviderId}; network: {audit.ProviderUsesNetwork}; " +
                $"called: {audit.ProviderCalled}.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"Input: {audit.ReceivedCharacters} chars; reply: {audit.ReplyCharacters} chars; " +
                $"history: {audit.HistoryTurns} turns; shared profile facts: {audit.SharedFacts}.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"CW policy: {audit.DecisionCode}; " +
                $"message: {audit.MessageCharacters} chars; " +
                $"duration: {audit.EstimatedDuration.TotalSeconds:0.0} s.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                "Text and callsigns are not written to output or audit; production settings are unchanged.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                "Formal QSO remains handled by the local deterministic StandardQsoAssistant.")
            .ConfigureAwait(false);
        return result.Decision.Allowed ? 0 : 4;
    }

    private static async Task<int> WriteUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: ai dry-run [--scenario <generic|wx|rig>] [--wpm <6-48>].")
            .ConfigureAwait(false);
        return 2;
    }
}
