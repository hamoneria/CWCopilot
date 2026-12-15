namespace CWCopilot.Contracts;

public sealed record AgentOperatorProfile(
    string Callsign,
    string? Name,
    string? Qth,
    string? Locator,
    string? Country,
    string? City);
