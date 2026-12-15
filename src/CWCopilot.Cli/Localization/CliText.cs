using System.Threading;

namespace CWCopilot.Cli;

internal static class CliText
{
    private static readonly AsyncLocal<CliLanguage?> Current = new();

    public static IDisposable Push(CliLanguage language)
    {
        CliLanguage? previous = Current.Value;
        Current.Value = language;
        return new Scope(previous);
    }

    public static string Get(string key)
    {
        IReadOnlyDictionary<string, string> catalog = Current.Value switch
        {
            CliLanguage.Russian => CliCatalogRu.Values,
            CliLanguage.German => CliCatalogDe.Values,
            _ => English
        };
        return catalog.TryGetValue(key, out string? value)
            ? value
            : English.TryGetValue(key, out string? fallback)
                ? fallback
                : key;
    }

    private static readonly Dictionary<string, string> English =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["unknown_command"] = "Error: unknown command. Use --help.",
            ["help"] =
                "CWCopilot CLI - local diagnostics and remote Agent control" +
                Environment.NewLine +
                Environment.NewLine +
                "Commands:" + Environment.NewLine +
                "Local/offline and receive-only diagnostics (physical TX is not used):" +
                Environment.NewLine +
                CliCommandReference.LocalDiagnostics +
                Environment.NewLine +
                "Explicit local hardware TX tests:" + Environment.NewLine +
                CliCommandReference.LocalHardwareTransmitTests +
                Environment.NewLine +
                "These explicit hardware workflows have their own confirmation and " +
                "restore checks." + Environment.NewLine +
                "Remote Agent control and robot TX:" + Environment.NewLine +
                CliCommandReference.RemoteAgentCommands +
                Environment.NewLine +
                "Remote TX is possible only through Agent safety gates: operator lease, " +
                "explicit arm/confirmation, TX watchdog, and lease-free STOP/restore." +
                Environment.NewLine
        };

    private sealed class Scope(CliLanguage? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}

internal static class CliCommandReference
{
    public const string LocalDiagnostics =
        "  doctor [--output <directory>]" + "\n" +
        "  devices serial|audio" + "\n" +
        "  settings ic7100 show|get|migrate|set" + "\n" +
        "  settings ai show|set" + "\n" +
        "  profile show|set" + "\n" +
        "  log add --call <call> --frequency-hz <Hz>" + "\n" +
        "  cw encode --text <text> [--wpm <5-60>]" + "\n" +
        "  bands cw" + "\n" +
        "  robot qso-dry-run --frequency-hz <Hz> --received <text>" + "\n" +
        "  ai dry-run | ai provider-test" + "\n" +
        "  audio analyze|decode|replay|monitor|probe" + "\n" +
        "  radio receive-audio-probe|monitor|cw-preflight|probe";

    public const string LocalHardwareTransmitTests =
        "  radio send-cw ic7100 ... | radio transmit-test ic7100 ...";

    public const string RemoteAgentCommands =
        "  agent health|status|stop|watch [--url <agent-url>]" + "\n" +
        "  agent radio connect|refresh|disconnect [--url <agent-url>]" + "\n" +
        "  agent audio start|stop [--url <agent-url>]" + "\n" +
        "  agent robot send-test --frequency-hz <Hz> --text <message> " +
        "--confirm QSO_ROBOT_TX_ARM [--power <0-255>] [--wpm <6-48>] " +
        "[--url <agent-url>]" + "\n" +
        "  agent robot qso --frequency-hz <Hz> --confirm QSO_ROBOT_TX_ARM " +
        "[--power <0-255>] [--wpm <6-48>] [--seconds <30-28800>] " +
        "[--url <agent-url>]" + "\n" +
        "  agent robot cq --frequency-hz <Hz> --confirm QSO_ROBOT_TX_ARM " +
        "[--power <0-255>] [--wpm <6-48>] [--seconds <30-28800>] " +
        "[--calls <1-3>] [--quiet-seconds <0-3600>] [--reply-seconds <5-120>] " +
        "[--cycle-seconds <5-7200>] [--max-tx <1-60>] [--url <agent-url>]" + "\n" +
        "  agent robot ai --frequency-hz <Hz> --remote-call <call> " +
        "--confirm AI_ROBOT_TX_AUTHORIZED [--power <0-255>] [--wpm <6-48>] " +
        "[--seconds <30-240>] [--messages <1-3>] [--url <agent-url>]";
}
