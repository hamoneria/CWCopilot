namespace CWCopilot.Cli;

internal static class CliCatalogRu
{
    public static readonly IReadOnlyDictionary<string, string> Values =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["unknown_command"] =
                "Ошибка: неизвестная команда. Используйте --help.",
            ["help"] =
                "CWCopilot CLI — локальная диагностика и управление удалённым Agent" +
                Environment.NewLine +
                Environment.NewLine +
                "Команды:" + Environment.NewLine +
                "Локальные/offline и приёмные диагностические команды " +
                "(физический TX не используется):" + Environment.NewLine +
                CliCommandReference.LocalDiagnostics +
                Environment.NewLine +
                "Явные локальные аппаратные TX-тесты:" + Environment.NewLine +
                CliCommandReference.LocalHardwareTransmitTests +
                Environment.NewLine +
                "Эти явные аппаратные сценарии имеют собственные confirmation и " +
                "проверки restore." + Environment.NewLine +
                "Управление удалённым Agent и robot TX:" + Environment.NewLine +
                CliCommandReference.RemoteAgentCommands +
                Environment.NewLine +
                "Удалённый TX возможен только через защитные шлюзы Agent: " +
                "управляющую аренду, явные arm/confirmation, TX watchdog и " +
                "доступный без аренды STOP/restore." + Environment.NewLine
        };
}
