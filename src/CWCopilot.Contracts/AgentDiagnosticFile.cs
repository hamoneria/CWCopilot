namespace CWCopilot.Contracts;

public sealed record AgentDiagnosticFile(
    string Name,
    long Length,
    DateTimeOffset LastWriteTimeUtc);
