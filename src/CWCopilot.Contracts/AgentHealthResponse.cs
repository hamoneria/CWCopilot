namespace CWCopilot.Contracts;

public sealed record AgentHealthResponse(
    string ProtocolVersion,
    string ServiceVersion,
    string Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset TimestampUtc,
    string AccessRole = "Robot",
    IReadOnlyList<string>? Capabilities = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? BuildId = null);
