using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.SimulatorHost;

namespace CWCopilot.VirtualAgent;

public sealed class VirtualAgentStateStore(VirtualAgentOptions options)
{
    private readonly string _path = Path.Combine(options.DataRoot, "state.json");

    public VirtualAgentPersistentState? Load()
    {
        if (!File.Exists(_path))
        {
            return null;
        }
        string json = File.ReadAllText(_path);
        return JsonSerializer.Deserialize<VirtualAgentPersistentState>(
            json,
            JsonOptions);
    }

    public void Save(VirtualAgentPersistentState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        string? directory = Path.GetDirectoryName(_path);
        Directory.CreateDirectory(directory!);
        string temporary = _path + ".tmp";
        File.WriteAllText(
            temporary,
            JsonSerializer.Serialize(state, JsonOptions));
        File.Move(temporary, _path, overwrite: true);
    }

    private static JsonSerializerOptions JsonOptions { get; } =
        CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
