namespace CWCopilot.Cli;

internal static class CliCatalogDe
{
    public static readonly IReadOnlyDictionary<string, string> Values =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["unknown_command"] =
                "Fehler: unbekannter Befehl. Verwenden Sie --help.",
            ["help"] =
                "CWCopilot CLI - lokale Diagnose und entfernte Agent-Steuerung" +
                Environment.NewLine +
                Environment.NewLine +
                "Befehle:" + Environment.NewLine +
                "Lokale/Offline- und reine Empfangsdiagnose " +
                "(physisches TX wird nicht verwendet):" + Environment.NewLine +
                CliCommandReference.LocalDiagnostics +
                Environment.NewLine +
                "Explizite lokale Hardware-TX-Tests:" + Environment.NewLine +
                CliCommandReference.LocalHardwareTransmitTests +
                Environment.NewLine +
                "Diese expliziten Hardware-Abläufe besitzen eigene Bestätigungs- und " +
                "Wiederherstellungsprüfungen." + Environment.NewLine +
                "Entfernte Agent-Steuerung und Robot-TX:" + Environment.NewLine +
                CliCommandReference.RemoteAgentCommands +
                Environment.NewLine +
                "Entferntes TX ist nur über die Agent-Sicherheitssperren möglich: " +
                "Bediener-Lease, ausdrückliches Arm/Confirmation, TX-Watchdog und " +
                "STOP/Restore ohne Lease." + Environment.NewLine
        };
}
