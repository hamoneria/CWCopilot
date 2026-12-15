using System.Text.RegularExpressions;

namespace CWCopilot.Domain.Qso;

public static partial class CqMessageParser
{
    private static string[] Tokens(string text) =>
        Regex.Replace(text.ToUpperInvariant(), "[^A-Z0-9/?]+", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static bool TryGetCallingStation(string text, out string? callsign)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        callsign = null;
        string[] tokens = Tokens(text);
        int cq = Array.IndexOf(tokens, "CQ");
        int de = Array.IndexOf(tokens, "DE");
        if (cq < 0 || (de >= 0 && de < cq) || tokens.Take(cq).Any(IsStationCallsign)) return false;
        int start = de >= 0 ? de + 1 : cq + 1;
        if (de >= 0 && tokens.Take(de).Any(IsStationCallsign)) return false;
        if (de < 0)
            while (start < tokens.Length && tokens[start] is "CQ" or "DX" or "TEST") start++;
        if (start >= tokens.Length || !IsStationCallsign(tokens[start])) return false;
        string candidate = tokens[start];
        if (tokens.Skip(start + 1).Any(t => IsStationCallsign(t) && t != candidate)) return false;
        callsign = candidate;
        return true;
    }

    // Направленные и контестовые вызовы остаются видны оператору, но не запускают автомат.
    public static bool IsOpenCq(string text)
    {
        string[] tokens = Tokens(text);
        if (!tokens.Contains("CQ", StringComparer.Ordinal)) return true;
        return TryGetCallingStation(text, out string? call) &&
            tokens.All(t => t == call || t is "CQ" or "DE" or "K" or "KN" or "AR" or "BK" or "PSE");
    }

    public static bool ContainsCallsign(string text, string callsign)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(callsign);
        return Tokens(text).Contains(callsign.Trim().ToUpperInvariant(), StringComparer.Ordinal);
    }

    public static bool TryGetRemoteStation(string text, string ownCallsign, out string? remoteCallsign)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownCallsign);
        remoteCallsign = null;
        string own = ownCallsign.Trim().ToUpperInvariant();
        string[] tokens = Tokens(text);
        if (!tokens.Contains(own, StringComparer.Ordinal) || tokens.Contains("CQ", StringComparer.Ordinal)) return false;
        int de = Array.IndexOf(tokens, "DE");
        if (de >= 0)
        {
            if (de + 1 >= tokens.Length || !tokens.Take(de).Contains(own, StringComparer.Ordinal) ||
                tokens.Take(de).Any(t => IsStationCallsign(t) && t != own) ||
                !IsStationCallsign(tokens[de + 1]) || tokens[de + 1] == own) return false;
            string sender = tokens[de + 1];
            if (tokens.Skip(de + 2).Any(t => IsStationCallsign(t) && t != sender && t != own)) return false;
            remoteCallsign = sender;
            return true;
        }
        string[] others = tokens.Where(t => t != own && IsStationCallsign(t)).Distinct(StringComparer.Ordinal).ToArray();
        if (others.Length != 1) return false;
        remoteCallsign = others[0];
        return true;
    }

    public static bool MatchesAddresses(string text, string sender, string recipient)
    {
        string[] tokens = Tokens(text);
        if (tokens.Any(t => t.Contains('?') || (IsStationCallsign(t) && t != sender && t != recipient))) return false;
        if (tokens.Contains("DE", StringComparer.Ordinal))
            return TryGetRemoteStation(text, recipient, out string? other) && other == sender;
        return !tokens.Contains("CQ", StringComparer.Ordinal) &&
            (!tokens.Contains(sender, StringComparer.Ordinal) || tokens.Contains(recipient, StringComparer.Ordinal));
    }

    public static bool IsStationCallsign(string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length is < 3 or > 24 ||
            token.StartsWith("RST", StringComparison.Ordinal)) return false;
        string[] parts = token.Split('/');
        if (parts.Length > 3 || parts.Any(p => p.Length == 0)) return false;
        int core = Array.FindIndex(parts, p => CallsignRegex().IsMatch(p));
        if (core is < 0 or > 1 || parts.Length > core + 2) return false;
        if (core == 1 && (parts[0].Length > 4 || !parts[0].All(char.IsAsciiLetterOrDigit) ||
            !parts[0].Any(char.IsAsciiLetter))) return false;
        return parts.Length == core + 1 || parts[^1] is "P" or "M" or "MM" or "AM" or "QRP" ||
            (parts[^1].Length <= 2 && parts[^1].All(char.IsAsciiDigit));
    }

    // Цифра района должна следовать за префиксом с буквой. 5NN и 20M не позывные.
    [GeneratedRegex("^(?:[A-Z]{1,3}|[0-9][A-Z]{1,2})[0-9]{1,4}[A-Z]{1,6}$", RegexOptions.CultureInvariant)]
    private static partial Regex CallsignRegex();
}
