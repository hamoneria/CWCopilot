namespace CWCopilot.Contracts;

public sealed record AgentDiagnosticsResponse(
    IReadOnlyList<AgentDiagnosticFile> Files);
