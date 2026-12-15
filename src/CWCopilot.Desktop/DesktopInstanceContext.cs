using System.IO;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

internal static class DesktopInstanceContext
{
    public const string DefaultInstanceName = "default";
    private const int MaximumInstanceNameLength = 48;
    private static string _instanceName = DefaultInstanceName;

    public static string InstanceName => _instanceName;

    public static bool IsDefault =>
        _instanceName.Equals(DefaultInstanceName, StringComparison.OrdinalIgnoreCase);

    public static void Configure(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string? value = null;
        for (int index = 0; index < arguments.Count; index++)
        {
            string argument = arguments[index];
            if (argument.Equals("--instance", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("--profile", StringComparison.OrdinalIgnoreCase))
            {
                if (value is not null || index + 1 >= arguments.Count)
                {
                    throw new InvalidOperationException(
                        "Desktop instance must be specified exactly once.");
                }

                value = arguments[++index];
                continue;
            }

            const string instancePrefix = "--instance=";
            const string profilePrefix = "--profile=";
            if (argument.StartsWith(instancePrefix, StringComparison.OrdinalIgnoreCase) ||
                argument.StartsWith(profilePrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (value is not null)
                {
                    throw new InvalidOperationException(
                        "Desktop instance must be specified exactly once.");
                }

                int separator = argument.IndexOf('=');
                value = argument[(separator + 1)..];
            }
        }

        if (value is not null && string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                "Desktop instance name cannot be empty.");
        }

        _instanceName = Normalize(value);
    }

    public static CWCopilotDataPaths ResolveDataPaths(string productBaseDirectory)
    {
        if (ProductLaunchContext.ClientPaths is { } productPaths) return productPaths;
        CWCopilotDataPaths paths = CWCopilotDataPaths.Resolve(productBaseDirectory);
        if (IsDefault)
        {
            return paths;
        }

        return paths with
        {
            UserRoot = Path.Combine(paths.UserRoot, "instances", _instanceName)
        };
    }

    public static string CredentialPrefix(string category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        string normalized = category.Trim().Trim('/');
        return IsDefault
            ? $"CWCopilot/{normalized}/"
            : $"CWCopilot/Instances/{_instanceName}/{normalized}/";
    }

    public static string RestartArguments =>
        ProductLaunchContext.Enabled ? ProductLaunchContext.RestartArguments :
        IsDefault ? string.Empty : $"--instance {QuoteArgument(_instanceName)}";

    public static string BuildWindowTitle() =>
        IsDefault
            ? "CWCopilot"
            : $"CWCopilot · {_instanceName}";

    internal static string Normalize(string? value)
    {
        string normalized = string.IsNullOrWhiteSpace(value)
            ? DefaultInstanceName
            : value.Trim().ToLowerInvariant();
        if (normalized.Length is < 1 or > MaximumInstanceNameLength ||
            !normalized.All(static character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            throw new InvalidOperationException(
                "Desktop instance name must contain only ASCII letters, digits, '-' or '_'.");
        }

        return normalized;
    }

    private static string QuoteArgument(string value) =>
        value.Any(char.IsWhiteSpace) ? $"\"{value.Replace("\"", "\\\"")}\"" : value;
}
