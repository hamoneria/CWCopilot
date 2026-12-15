using System.Globalization;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Cli;

public static class AiSettingsCliCommand
{
    private static readonly string[] AllowedSharedFields =
        ["name", "qth", "locator", "country", "city"];

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        AiProviderSettingsStore store,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(store);
        if (args.Count < 3 ||
            !args[0].Equals("settings", StringComparison.OrdinalIgnoreCase) ||
            !args[1].Equals("ai", StringComparison.OrdinalIgnoreCase))
        {
            return await WriteUsageErrorAsync(output).ConfigureAwait(false);
        }

        try
        {
            if (args[2].Equals("show", StringComparison.OrdinalIgnoreCase) && args.Count == 3)
            {
                return await ShowAsync(
                        await store.LoadAsync(cancellationToken).ConfigureAwait(false),
                        output)
                    .ConfigureAwait(false);
            }

            if (!args[2].Equals("set", StringComparison.OrdinalIgnoreCase))
            {
                return await WriteUsageErrorAsync(output).ConfigureAwait(false);
            }

            AiProviderSettings settings = await store.LoadAsync(cancellationToken)
                .ConfigureAwait(false);
            for (int index = 3; index < args.Count; index += 2)
            {
                if (index + 1 >= args.Count)
                {
                    return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                }

                string option = args[index];
                string value = args[index + 1];
                if (option.Equals("--provider", StringComparison.OrdinalIgnoreCase))
                {
                    settings = settings with { ProviderId = value };
                }
                else if (option.Equals("--model", StringComparison.OrdinalIgnoreCase))
                {
                    settings = settings with { Model = Optional(value) };
                }
                else if (option.Equals("--endpoint", StringComparison.OrdinalIgnoreCase))
                {
                    settings = settings with { Endpoint = Optional(value) };
                }
                else if (option.Equals("--history", StringComparison.OrdinalIgnoreCase))
                {
                    if (!int.TryParse(
                            value,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out int maximumHistoryTurns) ||
                        maximumHistoryTurns is < 1 or > 20)
                    {
                        return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                    }

                    settings = settings with { MaximumHistoryTurns = maximumHistoryTurns };
                }
                else if (option.Equals("--gigachat-scope", StringComparison.OrdinalIgnoreCase))
                {
                    settings = settings with { GigaChatScope = value };
                }
                else if (option.Equals("--preview", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryParseBoolean(value, out bool previewEnabled))
                    {
                        return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                    }

                    settings = settings with { PreviewEnabled = previewEnabled };
                }
                else if (option.Equals("--robot", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryParseBoolean(value, out bool robotEnabled))
                    {
                        return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                    }

                    settings = settings with { Enabled = robotEnabled };
                }
                else if (option.Equals("--share", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryParseSharedFields(value, out HashSet<string>? shared))
                    {
                        return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                    }

                    settings = settings with
                    {
                        ShareName = shared!.Contains("name"),
                        ShareQth = shared.Contains("qth"),
                        ShareLocator = shared.Contains("locator"),
                        ShareCountry = shared.Contains("country"),
                        ShareCity = shared.Contains("city")
                    };
                }
                else
                {
                    return await WriteUsageErrorAsync(output).ConfigureAwait(false);
                }
            }

            await store.SaveAsync(settings, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync(
                    "AI settings were saved locally; " +
                    "the API key is entered separately in the protected Desktop field.")
                .ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or
                                           IOException or
                                           UnauthorizedAccessException)
        {
            await output.WriteLineAsync(
                    $"Local AI settings error: " +
                    DiagnosticTextSanitizer.Sanitize(exception.Message))
                .ConfigureAwait(false);
            return 5;
        }
    }

    private static async Task<int> ShowAsync(
        AiProviderSettings settings,
        TextWriter output)
    {
        string[] shared = AllowedSharedFields.Where(field => field switch
        {
            "name" => settings.ShareName,
            "qth" => settings.ShareQth,
            "locator" => settings.ShareLocator,
            "country" => settings.ShareCountry,
            "city" => settings.ShareCity,
            _ => false
        }).ToArray();
        await output.WriteLineAsync($"AI robot enabled: {settings.Enabled}.")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Provider: {settings.ProviderId}.").ConfigureAwait(false);
        await output.WriteLineAsync($"Model configured: {settings.Model is not null}.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"Credential reference configured: {settings.CredentialId is not null}.")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"GigaChat scope: {settings.GigaChatScope}.")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"AI preview enabled: {settings.PreviewEnabled}.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"Shared profile fields: {(shared.Length == 0 ? "none" : string.Join(',', shared))}.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"Maximum history turns: " +
                $"{settings.MaximumHistoryTurns.ToString(CultureInfo.InvariantCulture)}.")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                "AI robot runtime: headless only; every run requires confirmation and Agent arm.")
            .ConfigureAwait(false);
        return 0;
    }

    private static bool TryParseSharedFields(
        string value,
        out HashSet<string>? shared)
    {
        shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string field in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string normalized = field.Trim().ToLowerInvariant();
            if (!AllowedSharedFields.Contains(normalized, StringComparer.Ordinal))
            {
                shared = null;
                return false;
            }

            shared.Add(normalized);
        }

        return shared.Count > 0;
    }

    private static string? Optional(string value) => value == "-" ? null : value;

    private static async Task<int> WriteUsageErrorAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: settings ai show | settings ai set " +
                "[--provider <id>] [--model <id|->] [--endpoint <url|->] " +
                "[--gigachat-scope <GIGACHAT_API_PERS|GIGACHAT_API_B2B|GIGACHAT_API_CORP>] " +
                "[--preview <on|off>] [--robot <on|off>] [--history <1-20>] " +
                "[--share <name,qth,locator,country,city|none>].")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                "API keys are forbidden in CLI arguments; use the protected Desktop field.")
            .ConfigureAwait(false);
        return 2;
    }

    private static bool TryParseBoolean(string value, out bool result)
    {
        if (value.Equals("on", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            result = true;
            return true;
        }

        if (value.Equals("off", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            result = false;
            return true;
        }

        result = false;
        return false;
    }
}
