using System.Globalization;
using CWCopilot.Agent.Client;
using CWCopilot.AI;
using CWCopilot.Contracts;
using CWCopilot.Runtime.Ai;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Cli;

public static class AiRobotAgentCommand
{
    public const string Confirmation = "AI_ROBOT_TX_AUTHORIZED";

    public static async Task<int> RunAsync(
        IAgentApiClient agent,
        IReadOnlyList<string> args,
        int argumentCount,
        TextWriter output,
        bool persistAudit,
        AiProviderSettingsStore? settingsStore = null,
        IAiCredentialStore? credentialStore = null,
        AiConversationProviderFactory? providerFactory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        long? frequencyHz = null;
        string? remoteCallsign = null;
        int power = AgentProtocol.DefaultRfPowerLevel;
        int wordsPerMinute = 20;
        int seconds = 180;
        int maximumMessages = AgentProtocol.MaximumStandardQsoRobotMessagesPerArm;
        string? confirmation = null;
        for (int index = 3; index < argumentCount; index += 2)
        {
            if (index + 1 >= argumentCount)
            {
                return await WriteUsageAsync(output).ConfigureAwait(false);
            }

            string name = args[index];
            string value = args[index + 1];
            if (name.Equals("--frequency-hz", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedFrequency))
            {
                frequencyHz = parsedFrequency;
            }
            else if (name.Equals("--remote-call", StringComparison.OrdinalIgnoreCase))
            {
                remoteCallsign = value;
            }
            else if (name.Equals("--power", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedPower))
            {
                power = parsedPower;
            }
            else if (name.Equals("--wpm", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedWpm))
            {
                wordsPerMinute = parsedWpm;
            }
            else if (name.Equals("--seconds", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedSeconds))
            {
                seconds = parsedSeconds;
            }
            else if (name.Equals("--messages", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedMessages))
            {
                maximumMessages = parsedMessages;
            }
            else if (name.Equals("--confirm", StringComparison.OrdinalIgnoreCase))
            {
                confirmation = value;
            }
            else
            {
                return await WriteUsageAsync(output).ConfigureAwait(false);
            }
        }

        if (frequencyHz is null || string.IsNullOrWhiteSpace(remoteCallsign) ||
            !string.Equals(confirmation, Confirmation, StringComparison.Ordinal))
        {
            return await WriteUsageAsync(output).ConfigureAwait(false);
        }

        settingsStore ??= new AiProviderSettingsStore(
            Path.Combine(Environment.CurrentDirectory, "local", "settings", "ai.json"));
        credentialStore ??= new WindowsCredentialManagerAiStore();
        providerFactory ??= new AiConversationProviderFactory();
        AiProviderSettings settings = await settingsStore.LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!settings.Enabled)
        {
            await output.WriteLineAsync(
                    "AI robot is blocked by local settings. Enable the separate robot gate.")
                .ConfigureAwait(false);
            return 5;
        }

        AiProviderDescriptor descriptor = AiProviderCatalog.GetRequired(settings.ProviderId);
        if (descriptor.Protocol != AiProviderProtocol.Offline && !settings.PreviewEnabled)
        {
            await output.WriteLineAsync(
                    "Network AI robot is blocked because addressed CW text may not be sent to the provider.")
                .ConfigureAwait(false);
            return 5;
        }

        string expectedCredentialId = WindowsCredentialManagerAiStore.BuildCredentialId(
            settings.ProviderId);
        if (settings.CredentialId is not null &&
            !settings.CredentialId.Equals(expectedCredentialId, StringComparison.Ordinal))
        {
            await output.WriteLineAsync("The AI credential reference does not match the provider.")
                .ConfigureAwait(false);
            return 5;
        }

        string? credential = settings.CredentialId is null
            ? null
            : credentialStore.Read(expectedCredentialId);
        await output.WriteLineAsync(
                "WARNING: AI robot may send up to the requested number of real CW messages. " +
                "It only replies to the selected callsign; STOP is available without a lease.")
            .ConfigureAwait(false);
        AiRobotAuditJournal? journal = null;
        if (persistAudit)
        {
            journal = await AiRobotAuditJournal.CreateAsync(
                    Path.Combine(Environment.CurrentDirectory, "local", "diagnostics"),
                    DateTimeOffset.UtcNow,
                    cancellationToken)
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"Private metadata-only audit: {Path.GetFileName(journal.Path)}")
                .ConfigureAwait(false);
        }

        AiRobotAgentRunResult result;
        await using (journal)
        {
            using AiConversationProviderHandle providerHandle = providerFactory.Create(
                new AiProviderClientOptions(
                    settings.ProviderId,
                    settings.Model,
                    settings.Endpoint,
                    credential,
                    settings.GigaChatScope));
            AiRobotProgressAuditSink progress = new(output, journal);
            AiRobotAgentRunner runner = new(
                agent,
                providerHandle.Provider,
                new AiOperatorDisclosure(
                    settings.ShareName,
                    settings.ShareQth,
                    settings.ShareLocator,
                    settings.ShareCountry,
                    settings.ShareCity),
                TimeProvider.System,
                progress);
            result = await runner.RunAsync(
                    new AiRobotAgentRunOptions(
                        frequencyHz.Value,
                        remoteCallsign,
                        power,
                        wordsPerMinute,
                        seconds,
                        maximumMessages,
                        settings.MaximumHistoryTurns),
                    cancellationToken)
                .ConfigureAwait(false);
            if (journal is not null)
            {
                await journal.AppendResultAsync(result, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }

        await output.WriteLineAsync(
                $"AI robot outcome: {result.Outcome}; TX {result.MessagesSent}; STOP completed.")
            .ConfigureAwait(false);
        return result.Completed ? 0 : 8;
    }

    public static async Task<int> WriteUsageAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: agent robot ai --frequency-hz <Hz> --remote-call <call> " +
                $"--confirm {Confirmation} [--power <0-255>] [--wpm <6-48>] " +
                "[--seconds <30-240>] [--messages <1-3>].")
            .ConfigureAwait(false);
        return 2;
    }
}
