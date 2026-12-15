namespace CWCopilot.VirtualAgent;

public sealed record VirtualAgentOptions(
    Uri ListenUri,
    Uri EtherUri,
    string StationId,
    string DataRoot)
{
    public const int DefaultPort = 7340;

    public VirtualAgentOptions(
        Uri listenUri,
        Uri etherUri,
        string stationId)
        : this(
            listenUri,
            etherUri,
            ParseStationId(stationId),
            GetDefaultDataRoot(ParseStationId(stationId)))
    {
    }

    public static VirtualAgentOptions Parse(IReadOnlyList<string> args)
    {
        string host = "127.0.0.1";
        int port = DefaultPort;
        string? stationId = null;
        string? dataRoot = null;
        Uri etherUri = new("http://127.0.0.1:7330");
        for (int index = 0; index < args.Count; index++)
        {
            string argument = args[index];
            if (argument.StartsWith("--host=", StringComparison.OrdinalIgnoreCase))
            {
                host = ParseHost(argument[7..]);
            }
            else if (argument.Equals("--host", StringComparison.OrdinalIgnoreCase) &&
                     index + 1 < args.Count)
            {
                host = ParseHost(args[++index]);
            }
            else if (argument.StartsWith("--port=", StringComparison.OrdinalIgnoreCase))
            {
                port = ParsePort(argument[7..]);
            }
            else if (argument.Equals("--port", StringComparison.OrdinalIgnoreCase) &&
                     index + 1 < args.Count)
            {
                port = ParsePort(args[++index]);
            }
            else if (argument.StartsWith("--station-id=", StringComparison.OrdinalIgnoreCase))
            {
                stationId = ParseStationId(argument[13..]);
            }
            else if (argument.Equals("--station-id", StringComparison.OrdinalIgnoreCase) &&
                     index + 1 < args.Count)
            {
                stationId = ParseStationId(args[++index]);
            }
            else if (argument.StartsWith("--ether-url=", StringComparison.OrdinalIgnoreCase))
            {
                etherUri = ParseHttpOrigin(argument[12..], "Virtual Ether URL");
            }
            else if (argument.Equals("--ether-url", StringComparison.OrdinalIgnoreCase) &&
                     index + 1 < args.Count)
            {
                etherUri = ParseHttpOrigin(args[++index], "Virtual Ether URL");
            }
            else if (argument.StartsWith("--data-root=", StringComparison.OrdinalIgnoreCase))
            {
                dataRoot = ParseDataRoot(argument[12..]);
            }
            else if (argument.Equals("--data-root", StringComparison.OrdinalIgnoreCase) &&
                     index + 1 < args.Count)
            {
                dataRoot = ParseDataRoot(args[++index]);
            }
            else
            {
                throw new ArgumentException($"Unknown Virtual Agent argument: {argument}");
            }
        }

        if (stationId is null)
        {
            throw new ArgumentException(
                "Virtual Agent requires an explicit --station-id.");
        }

        dataRoot ??= GetDefaultDataRoot(stationId);
        return new VirtualAgentOptions(
            new UriBuilder(Uri.UriSchemeHttp, host, port).Uri,
            etherUri,
            stationId,
            dataRoot);
    }

    private static int ParsePort(string value) =>
        int.TryParse(
            value,
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out int port) &&
        port is >= 1024 and <= 65_535
            ? port
            : throw new ArgumentOutOfRangeException(
                nameof(value),
                "Virtual Agent port must be between 1024 and 65535.");

    private static string ParseHost(string value) =>
        System.Net.IPAddress.TryParse(value, out System.Net.IPAddress? address)
            ? address.ToString()
            : throw new ArgumentException(
                "Virtual Agent host must be an IPv4 or IPv6 address.");

    private static string ParseStationId(string value)
    {
        string normalized = value.Trim();
        if (normalized.Length is < 1 or > 64 ||
            normalized.Any(static character =>
                !(char.IsAsciiLetterOrDigit(character) ||
                  character is '-' or '_' or '.')))
        {
            throw new ArgumentException(
                "Station ID must contain 1-64 ASCII letters, digits, '.', '-' or '_'.");
        }
        return normalized;
    }

    private static Uri ParseHttpOrigin(string value, string name)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttp ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException(
                $"{name} must be an HTTP origin without a path, query or credentials.");
        }
        return uri;
    }

    private static string GetDefaultDataRoot(string stationId)
    {
        string parent = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "local", "virtual-agents"));
        string result = Path.GetFullPath(Path.Combine(parent, stationId));
        string prefix = parent.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!result.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Station data root escapes its private parent.");
        }
        return result;
    }

    private static string ParseDataRoot(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Virtual Agent data root cannot be empty.");
        }
        string result = Path.GetFullPath(
            Path.IsPathRooted(value)
                ? value
                : Path.Combine(AppContext.BaseDirectory, value));
        if (string.Equals(
            result,
            Path.GetPathRoot(result),
            StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Virtual Agent data root cannot be a filesystem root.");
        }
        return result;
    }
}
