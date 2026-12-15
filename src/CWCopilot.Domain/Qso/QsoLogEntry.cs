using CWCopilot.Domain.Radio;

namespace CWCopilot.Domain.Qso;

public sealed record QsoLogEntry
{
    public QsoLogEntry(
        DateTimeOffset startedAt,
        string callsign,
        RadioFrequency frequency,
        string? rstSent = null,
        string? rstReceived = null)
    {
        StartedAtUtc = startedAt.ToUniversalTime();
        Callsign = NormalizeCallsign(callsign, nameof(callsign));
        Frequency = frequency;
        RstSent = NormalizeReport(rstSent, nameof(rstSent));
        RstReceived = NormalizeReport(rstReceived, nameof(rstReceived));
    }

    public DateTimeOffset StartedAtUtc { get; }

    public string Callsign { get; }

    public RadioFrequency Frequency { get; }

    public string? RstSent { get; }

    public string? RstReceived { get; }

    private static string NormalizeCallsign(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        string normalized = value.Trim().ToUpperInvariant();
        if (normalized.Length > 32 ||
            normalized.Any(static character =>
                character is not (>= 'A' and <= 'Z') and
                not (>= '0' and <= '9') and
                not '/'))
        {
            throw new ArgumentException("Callsign must contain only A-Z, 0-9, or '/'.", parameterName);
        }

        return normalized;
    }

    private static string? NormalizeReport(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string normalized = value.Trim().ToUpperInvariant();
        if (normalized.Length > 6 ||
            normalized.Any(static character =>
                character is not (>= 'A' and <= 'Z') and
                not (>= '0' and <= '9')))
        {
            throw new ArgumentException("RST must contain only A-Z or 0-9.", parameterName);
        }

        return normalized;
    }
}
