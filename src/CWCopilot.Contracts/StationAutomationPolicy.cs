namespace CWCopilot.Contracts;

/// <summary>Окна в сохранённом часовом поясе. Бит 0 — понедельник, бит 6 — воскресенье.</summary>
public sealed record StationAutomationWindow(int Days, int StartMinute, int EndMinute);

public sealed record StationAutomationSchedule(string TimeZoneId, IReadOnlyList<StationAutomationWindow> Windows);

public enum RepeatQsoScope { SameBand, AnyBand }

public sealed record StationCorrespondentRules(
    IReadOnlyList<string> PriorityCallsigns,
    IReadOnlyList<string> ExcludedCallsigns,
    RepeatQsoScope RepeatScope = RepeatQsoScope.SameBand);

public sealed record StationAutomationDecision(long Sequence, DateTimeOffset TimestampUtc,
    string Code, string Explanation, string? Callsign = null);
