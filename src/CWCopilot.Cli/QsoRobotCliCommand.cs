using System.Globalization;
using System.Text.Json;
using CWCopilot.Application.Qso;
using CWCopilot.Domain.Operators;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Cli;

public static class QsoRobotCliCommand
{
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);

        try
        {
            OperatorProfile? profile = await new OperatorProfileStore(
                    Path.Combine(
                        Environment.CurrentDirectory,
                        "local",
                        "settings",
                        "operator.json"))
                .LoadAsync(cancellationToken)
                .ConfigureAwait(false);
            if (profile is null)
            {
                await output.WriteLineAsync(
                        "Error: configure the local operator profile first.")
                    .ConfigureAwait(false);
                return 2;
            }

            return await RunAsync(
                    args,
                    output,
                    profile,
                    DateTimeOffset.UtcNow,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidDataException or
                                           IOException or
                                           JsonException or
                                           UnauthorizedAccessException)
        {
            await output.WriteLineAsync(
                    $"Could not read the local profile: " +
                    DiagnosticTextSanitizer.Sanitize(exception.Message))
                .ConfigureAwait(false);
            return 5;
        }
    }

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        OperatorProfile operatorProfile,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(operatorProfile);

        long? frequencyHz = null;
        int wordsPerMinute = 20;
        int rfPowerLevel = 13;
        List<string> receivedMessages = [];
        if (args.Count < 4 ||
            !args[0].Equals("robot", StringComparison.OrdinalIgnoreCase) ||
            !args[1].Equals("qso-dry-run", StringComparison.OrdinalIgnoreCase))
        {
            return await WriteUsageErrorAsync(output).ConfigureAwait(false);
        }

        for (int index = 2; index < args.Count; index += 2)
        {
            if (index + 1 >= args.Count)
            {
                return await WriteUsageErrorAsync(output).ConfigureAwait(false);
            }

            string option = args[index];
            string value = args[index + 1];
            if (option.Equals("--frequency-hz", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
                {
                    return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                }

                frequencyHz = parsed;
            }
            else if (option.Equals("--received", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                }

                receivedMessages.Add(value);
            }
            else if (option.Equals("--wpm", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out wordsPerMinute) ||
                    wordsPerMinute is < 6 or > 48)
                {
                    return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                }
            }
            else if (option.Equals("--power", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out rfPowerLevel) ||
                    rfPowerLevel is < 0 or > 25)
                {
                    return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                }
            }
            else
            {
                return await WriteUsageErrorAsync(output).ConfigureAwait(false);
            }
        }

        if (frequencyHz is null || receivedMessages.Count == 0)
        {
            return await WriteUsageErrorAsync(output).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        QsoRobotDryRunSession session = new(
            operatorProfile,
            new QsoRobotSafetyPolicy(
                new QsoRobotSafetyOptions
                {
                    OperatorEnabled = true,
                    AgentAutomaticTransmitCapabilityEnabled = true
                }),
            frequencyHz.Value,
            rfPowerLevel,
            wordsPerMinute,
            startedAtUtc);

        await output.WriteLineAsync(
                "QSO robot dry-run: Agent, CAT, PTT, and TX are not used.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                "Enable gates are open only inside simulation; production TX settings are unchanged.")
            .ConfigureAwait(false);

        bool rejected = false;
        for (int index = 0; index < receivedMessages.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            QsoRobotDryRunEvent auditEvent = session.ProcessReceived(
                receivedMessages[index],
                startedAtUtc.AddSeconds(index + 1));
            rejected |= !auditEvent.Decision.Allowed &&
                auditEvent.Decision.Code != "no_action";
            string suggestion = auditEvent.SuggestionKind?.ToString() ?? "None";
            await output.WriteLineAsync(
                    $"Step {auditEvent.Sequence}: {auditEvent.PhaseBefore} -> " +
                    $"{auditEvent.PhaseAfter}; suggestion {suggestion}; " +
                    $"{auditEvent.MessageCharacters} chars; " +
                    $"{auditEvent.EstimatedDuration.TotalSeconds:0.0} s; " +
                    $"decision {auditEvent.Decision.Code}.")
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync($"Final phase: {session.Phase}.").ConfigureAwait(false);
        await output.WriteLineAsync(
                "The audit contains metadata only; received and prepared text is not stored.")
            .ConfigureAwait(false);
        return rejected ? 4 : 0;
    }

    private static async Task<int> WriteUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: robot qso-dry-run --frequency-hz <Hz> " +
                "--received <text> [--received <text> ...] [--wpm <6-48>] [--power <0-25>].")
            .ConfigureAwait(false);
        return 2;
    }
}
