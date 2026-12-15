namespace CWCopilot.Contracts;

public sealed record AgentEvent(
    long Sequence,
    DateTimeOffset TimestampUtc,
    AgentEventType Type,
    string Message,
    long StatusRevision,
    AgentDecodedCwMessage? DecodedCw = null,
    AgentAudioVisualizationFrame? AudioVisualization = null,
    string? Code = null,
    AgentLogbookEntry? LoggedQso = null,
    AgentCwReceptionFrame? CwReception = null,
    AgentDecodedCwMessage? UncertainCw = null);
