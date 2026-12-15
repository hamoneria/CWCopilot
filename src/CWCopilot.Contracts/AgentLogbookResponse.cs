namespace CWCopilot.Contracts;

public sealed record AgentLogbookResponse(
    int TotalCount,
    IReadOnlyList<AgentLogbookEntry> Entries);
