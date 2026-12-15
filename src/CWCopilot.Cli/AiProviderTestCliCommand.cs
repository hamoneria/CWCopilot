using CWCopilot.AI;
using CWCopilot.Cli.Diagnostics;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Cli;

public static class AiProviderTestCliCommand
{
    public const string Confirmation = "AI_API_TEST_AUTHORIZED";

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        AiProviderSettingsStore settingsStore,
        IAiCredentialStore credentialStore,
        AiProviderConnectionTester? tester = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(credentialStore);
        if (args.Count != 4 ||
            !args[0].Equals("ai", StringComparison.OrdinalIgnoreCase) ||
            !args[1].Equals("provider-test", StringComparison.OrdinalIgnoreCase) ||
            !args[2].Equals("--confirm", StringComparison.OrdinalIgnoreCase) ||
            !args[3].Equals(Confirmation, StringComparison.Ordinal))
        {
            await output.WriteLineAsync(
                    $"Error: ai provider-test --confirm {Confirmation}.")
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    "The command sends only a synthetic request; a cloud API may count it as billable. TX is unavailable.")
                .ConfigureAwait(false);
            return 2;
        }

        try
        {
            AiProviderSettings settings = await settingsStore.LoadAsync(cancellationToken)
                .ConfigureAwait(false);
            string expectedCredentialId = WindowsCredentialManagerAiStore.BuildCredentialId(
                settings.ProviderId);
            if (settings.CredentialId is not null &&
                !settings.CredentialId.Equals(expectedCredentialId, StringComparison.Ordinal))
            {
                throw new AiProviderException(
                    "credential_reference_invalid",
                    "The AI credential reference does not match the selected provider.");
            }

            string? credential = settings.CredentialId is null
                ? null
                : credentialStore.Read(expectedCredentialId);
            AiProviderConnectionResult result = await (tester ?? new AiProviderConnectionTester())
                .TestAsync(
                    new AiProviderClientOptions(
                        settings.ProviderId,
                        settings.Model,
                        settings.Endpoint,
                        credential,
                        settings.GigaChatScope),
                    cancellationToken)
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"AI provider test: PASS; provider={result.ProviderId}; " +
                    $"elapsed_ms={result.Elapsed.TotalMilliseconds:0}; " +
                    $"reply_chars={result.ReplyCharacters}; synthetic=true; TX=false.")
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    "The key, request, and response text were not written to the console or diagnostic log.")
                .ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is AiProviderException or
            InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            string message = DiagnosticTextSanitizer.Sanitize(exception.Message);
            await output.WriteLineAsync($"AI provider test: FAIL; {message}")
                .ConfigureAwait(false);
            await output.WriteLineAsync("TX=false; no fallback reply was created.")
                .ConfigureAwait(false);
            return 7;
        }
    }
}
