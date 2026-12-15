using System.Collections.ObjectModel;
using System.Globalization;
using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.Desktop.ViewModels;

internal sealed class StationAutomationPolicyEditor
{
    internal StationAutomationPolicyEditor(StationAutomationSettings source)
    {
        ScheduleEnabled = source.Schedule is not null;
        TimeZoneId = source.Schedule?.TimeZoneId ?? TimeZoneInfo.Local.Id;
        foreach (StationAutomationWindow window in source.Schedule?.Windows ?? []) Windows.Add(new(window));
        if (Windows.Count == 0) AddWindow();
        Priority = string.Join(Environment.NewLine, source.Correspondents?.PriorityCallsigns ?? []);
        Excluded = string.Join(Environment.NewLine, source.Correspondents?.ExcludedCallsigns ?? []);
        AllBands = source.Correspondents?.RepeatScope == RepeatQsoScope.AnyBand;
        MaximumTransmissions = source.MaximumTotalTransmissions.ToString(CultureInfo.CurrentCulture);
    }

    public bool ScheduleEnabled { get; set; }
    public string TimeZoneId { get; set; }
    public ObservableCollection<WindowRow> Windows { get; } = [];
    public string Priority { get; set; }
    public string Excluded { get; set; }
    public bool AllBands { get; set; }
    public string MaximumTransmissions { get; set; }

    public void AddWindow() => Windows.Add(new(new(127, 9 * 60, 18 * 60)));

    internal StationAutomationSettings Apply(StationAutomationSettings source)
    {
        if (!int.TryParse(MaximumTransmissions, NumberStyles.None, CultureInfo.CurrentCulture, out int limit) ||
            limit is < 1 or > AgentProtocol.MaximumCqRobotTransmissionsPerSession)
            throw new ArgumentException(UiText.Format("AutomationLimitInvalid", AgentProtocol.MaximumCqRobotTransmissionsPerSession));
        StationAutomationSchedule? schedule = ScheduleEnabled
            ? new(TimeZoneId, Windows.Select(window => window.ToContract()).ToArray()) : null;
        string[] priority = ParseCallsigns(Priority);
        string[] excluded = ParseCallsigns(Excluded);
        StationCorrespondentRules? rules = priority.Length == 0 && excluded.Length == 0 && !AllBands
            ? null : new(priority, excluded, AllBands ? RepeatQsoScope.AnyBand : RepeatQsoScope.SameBand);
        StationAutomationSchedulePolicy.Validate(schedule, rules);
        return source with { Schedule = schedule, Correspondents = rules, MaximumTotalTransmissions = limit };
    }

    internal static bool SamePolicy(StationAutomationSettings first, StationAutomationSettings second) =>
        first.MaximumTotalTransmissions == second.MaximumTotalTransmissions &&
        first.Schedule?.TimeZoneId == second.Schedule?.TimeZoneId &&
        (first.Schedule?.Windows ?? []).SequenceEqual(second.Schedule?.Windows ?? []) &&
        (first.Correspondents?.RepeatScope ?? RepeatQsoScope.SameBand) == (second.Correspondents?.RepeatScope ?? RepeatQsoScope.SameBand) &&
        (first.Correspondents?.PriorityCallsigns ?? []).SequenceEqual(second.Correspondents?.PriorityCallsigns ?? []) &&
        (first.Correspondents?.ExcludedCallsigns ?? []).SequenceEqual(second.Correspondents?.ExcludedCallsigns ?? []);

    private static string[] ParseCallsigns(string text) => text.ToUpperInvariant()
        .Split([' ', '\r', '\n', '\t', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal sealed class WindowRow(StationAutomationWindow window)
    {
        public string Start { get; set; } = FormatTime(window.StartMinute);
        public string End { get; set; } = FormatTime(window.EndMinute);
        public IReadOnlyList<DayChoice> Days { get; } = Enumerable.Range(0, 7)
            .Select(index => new DayChoice(index, (window.Days & (1 << index)) != 0)).ToArray();

        public StationAutomationWindow ToContract() =>
            new(Days.Where(day => day.Selected).Sum(day => 1 << day.Index), ParseTime(Start), ParseTime(End));

        private static string FormatTime(int minute) => new TimeOnly(minute / 60, minute % 60)
            .ToString("HH:mm", CultureInfo.InvariantCulture);
        private static int ParseTime(string text)
        {
            if (!TimeOnly.TryParseExact(text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out TimeOnly time)) throw new ArgumentException(UiText.Get("AutomationTimeInvalid"));
            return time.Hour * 60 + time.Minute;
        }
    }

    internal sealed class DayChoice(int index, bool selected)
    {
        public int Index { get; } = index;
        public bool Selected { get; set; } = selected;
        public string Name { get; } = CultureInfo.CurrentUICulture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((index + 1) % 7));
    }
}
