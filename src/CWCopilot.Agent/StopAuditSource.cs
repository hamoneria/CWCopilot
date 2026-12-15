namespace CWCopilot.Agent;

public static class StopAuditSource
{
    public const string Unidentified = "unidentified-authenticated-client";

    public static string Normalize(string? value)
    {
        string candidate = value?.Trim() ?? string.Empty;
        if (candidate.Length is < 1 or > 64)
        {
            return Unidentified;
        }

        foreach (char character in candidate)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_' and not '.')
            {
                return Unidentified;
            }
        }

        return candidate;
    }
}
