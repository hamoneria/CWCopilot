namespace CWCopilot.Contracts;

public sealed record UpdateOperatorProfileRequest(
    string Callsign,
    string? Name = null,
    string? Qth = null,
    string? Locator = null,
    string? Country = null,
    string? City = null);
