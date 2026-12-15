namespace CWCopilot.Domain.Operators;

public sealed record OperatorProfile
{
    public OperatorProfile(
        string callsign,
        string? name = null,
        string? qth = null,
        string? locator = null,
        string? country = null,
        string? city = null)
    {
        Callsign = NormalizeRequired(callsign, nameof(callsign));
        Name = NormalizeOptional(name);
        Qth = NormalizeOptional(qth);
        Locator = NormalizeOptional(locator);
        Country = NormalizeOptional(country);
        City = NormalizeOptional(city);
    }

    public string Callsign { get; }

    public string? Name { get; }

    public string? Qth { get; }

    public string? Locator { get; }

    public string? Country { get; }

    public string? City { get; }

    private static string NormalizeRequired(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value.Trim().ToUpperInvariant();
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
}
