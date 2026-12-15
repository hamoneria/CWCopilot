namespace CWCopilot.SimulatorHost;

public sealed record SimulatorHostOptions(
    Uri ListenUri,
    bool AllowLan,
    int? ParentProcessId = null)
{
    public const int DefaultPort = 7330;

    public static SimulatorHostOptions Parse(IReadOnlyList<string> args)
    {
        bool allowLan = true;
        string? explicitHost = null;
        int? parentProcessId = null;
        int port = DefaultPort;
        for (int index = 0; index < args.Count; index++)
        {
            string argument = args[index];
            if (argument.Equals("--allow-lan", StringComparison.OrdinalIgnoreCase))
            {
                allowLan = true;
                explicitHost ??= "0.0.0.0";
                continue;
            }

            if (argument.Equals("--loopback", StringComparison.OrdinalIgnoreCase))
            {
                allowLan = false;
                explicitHost = "127.0.0.1";
                continue;
            }

            if (argument.StartsWith("--host=", StringComparison.OrdinalIgnoreCase))
            {
                explicitHost = ParseHost(argument[7..]);
                continue;
            }

            if (argument.Equals("--host", StringComparison.OrdinalIgnoreCase) &&
                index + 1 < args.Count)
            {
                explicitHost = ParseHost(args[++index]);
                continue;
            }

            if (argument.StartsWith("--port=", StringComparison.OrdinalIgnoreCase))
            {
                port = ParsePort(argument[7..]);
                continue;
            }

            if (argument.StartsWith(
                    "--parent-pid=",
                    StringComparison.OrdinalIgnoreCase))
            {
                parentProcessId = ParseProcessId(argument[13..]);
                continue;
            }

            if (argument.Equals("--parent-pid", StringComparison.OrdinalIgnoreCase) &&
                index + 1 < args.Count)
            {
                parentProcessId = ParseProcessId(args[++index]);
                continue;
            }

            if (argument.Equals("--port", StringComparison.OrdinalIgnoreCase) &&
                index + 1 < args.Count)
            {
                port = ParsePort(args[++index]);
                continue;
            }

            throw new ArgumentException($"Unknown SimulatorHost argument: {argument}");
        }

        string host = explicitHost ?? "0.0.0.0";
        allowLan = !System.Net.IPAddress.IsLoopback(
            System.Net.IPAddress.Parse(host));
        return new SimulatorHostOptions(
            new UriBuilder(Uri.UriSchemeHttp, host, port).Uri,
            allowLan,
            parentProcessId);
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
                "SimulatorHost port must be between 1024 and 65535.");

    private static string ParseHost(string value) =>
        System.Net.IPAddress.TryParse(value, out System.Net.IPAddress? address)
            ? address.ToString()
            : throw new ArgumentException(
                "SimulatorHost host must be an IPv4 or IPv6 address.");

    private static int ParseProcessId(string value) =>
        int.TryParse(
            value,
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out int processId) &&
        processId > 0
            ? processId
            : throw new ArgumentOutOfRangeException(
                nameof(value),
                "Parent process ID must be a positive integer.");

}
