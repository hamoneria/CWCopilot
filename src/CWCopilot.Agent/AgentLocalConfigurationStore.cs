using System.Text.Json;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Agent;

internal static class AgentLocalConfigurationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public static async Task SaveAsync(
        bool trustedNetworkMode,
        bool automaticTxCapabilityEnabled,
        CancellationToken cancellationToken = default)
    {
        string directory = CWCopilotDataPaths.Resolve(
            AppContext.BaseDirectory).MachineSettingsDirectory;
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "agent.json");
        string temporaryPath = path + ".tmp";
        object document = new
        {
            CWCopilot = new
            {
                Agent = new
                {
                    Url = trustedNetworkMode
                        ? "http://0.0.0.0:7310"
                        : AgentOptions.DefaultUrl,
                    RemoteAccessEnabled = trustedNetworkMode,
                    TrustedNetworkMode = trustedNetworkMode,
                    AutomaticTxCapabilityEnabled = automaticTxCapabilityEnabled
                }
            }
        };
        await File.WriteAllTextAsync(
                temporaryPath,
                JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
        File.Move(temporaryPath, path, overwrite: true);
    }
}
