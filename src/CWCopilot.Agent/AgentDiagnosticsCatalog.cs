using CWCopilot.Contracts;

namespace CWCopilot.Agent;

public sealed class AgentDiagnosticsCatalog(string directoryPath)
{
    private static readonly HashSet<string> AllowedExtensions = new(
        [".log", ".txt"],
        StringComparer.OrdinalIgnoreCase);
    private readonly string _directoryPath = Path.GetFullPath(
        string.IsNullOrWhiteSpace(directoryPath)
            ? throw new ArgumentException("Diagnostics path cannot be empty.", nameof(directoryPath))
            : directoryPath);

    public AgentDiagnosticsResponse GetRecent(int limit)
    {
        int take = Math.Clamp(limit, 1, 100);
        if (!Directory.Exists(_directoryPath))
        {
            return new AgentDiagnosticsResponse([]);
        }

        AgentDiagnosticFile[] files = new DirectoryInfo(_directoryPath)
            .EnumerateFiles()
            .Where(static file => AllowedExtensions.Contains(file.Extension))
            .OrderByDescending(static file => file.LastWriteTimeUtc)
            .Take(take)
            .Select(static file => new AgentDiagnosticFile(
                file.Name,
                file.Length,
                new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)))
            .ToArray();
        return new AgentDiagnosticsResponse(files);
    }
}
