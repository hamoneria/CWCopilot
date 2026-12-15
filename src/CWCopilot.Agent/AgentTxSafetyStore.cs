namespace CWCopilot.Agent;

/// <summary>Сохраняет незавершённую передачу до подтверждения RX, включая аварийный перезапуск.</summary>
public sealed class AgentTxSafetyStore(string directory)
{
    private readonly string _path = Path.Combine(Path.GetFullPath(directory), "tx-safety.pending");
    private readonly object _sync = new();

    public bool RequiresRecovery => File.Exists(_path);

    public void MarkUnconfirmed()
    {
        lock (_sync)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using FileStream file = new(_path, FileMode.Create, FileAccess.Write, FileShare.Read,
                4096, FileOptions.WriteThrough);
            file.Write("RX confirmation required"u8);
            file.Flush(flushToDisk: true);
        }
    }

    public void ConfirmReceive()
    {
        lock (_sync) File.Delete(_path);
    }
}
