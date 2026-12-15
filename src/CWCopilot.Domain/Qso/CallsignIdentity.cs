namespace CWCopilot.Domain.Qso;

public static class CallsignIdentity
{
    private static readonly HashSet<string> OperationalSuffixes =
        new(StringComparer.Ordinal)
        {
            "P",
            "M",
            "MM",
            "AM",
            "QRP"
        };

    public static string NormalizeBase(string callsign)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callsign);
        string normalized = callsign.Trim().ToUpperInvariant();
        if (normalized.Length > 32 ||
            normalized.Any(static character =>
                character is not (>= 'A' and <= 'Z') and
                not (>= '0' and <= '9') and
                not '/'))
        {
            throw new ArgumentException(
                "Callsign must contain only A-Z, 0-9, or '/'.",
                nameof(callsign));
        }

        string[] parts = normalized.Split(
            '/',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return normalized;
        }

        string suffix = parts[^1];
        bool operationalSuffix = OperationalSuffixes.Contains(suffix) ||
            suffix.Length <= 2 && suffix.All(char.IsAsciiDigit);
        return operationalSuffix
            ? string.Join('/', parts[..^1])
            : normalized;
    }
}
