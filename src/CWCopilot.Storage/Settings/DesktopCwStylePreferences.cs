namespace CWCopilot.Storage.Settings;

public sealed record DesktopCwStylePreferences(
    int WordsPerMinute = 20,
    bool UseHumanizedTiming = false);
