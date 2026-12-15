namespace CWCopilot.Runtime.Diagnostics;

public static class DiagnosticTextSanitizer
{
    public static string Sanitize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        string sanitized = value.ReplaceLineEndings(" ");
        sanitized = ReplaceIfPresent(sanitized, Environment.CurrentDirectory, "<working-directory>");
        sanitized = ReplaceIfPresent(sanitized, AppContext.BaseDirectory, "<app-directory>");
        sanitized = ReplaceIfPresent(
            sanitized,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "<user-profile>");
        sanitized = ReplaceIfPresent(sanitized, Environment.UserName, "<user>");
        return sanitized;
    }

    private static string ReplaceIfPresent(string source, string value, string replacement) =>
        string.IsNullOrWhiteSpace(value)
            ? source
            : source.Replace(value, replacement, StringComparison.OrdinalIgnoreCase);
}
