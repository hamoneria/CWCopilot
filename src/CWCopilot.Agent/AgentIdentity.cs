namespace CWCopilot.Agent;

public sealed record AgentIdentity(string Id, bool IsTraining)
{
    public static AgentIdentity Load(string directory, bool training)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "server-id.txt");
        if (!File.Exists(path))
        {
            try
            {
                using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using StreamWriter writer = new(stream);
                writer.Write(Guid.NewGuid().ToString("N"));
            }
            catch (IOException) when (File.Exists(path)) { }
        }
        string id = File.ReadAllText(path).Trim();
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("Повреждён идентификатор станции.");
        return new(id, training);
    }
}
