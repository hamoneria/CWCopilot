using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;

namespace CWCopilot.Agent;

public sealed record StationAutomationInterval(DateTimeOffset OpensAtUtc, DateTimeOffset ClosesAtUtc);

/// <summary>Расписание не даёт разрешение TX: оно только сужает уже подтверждённую сессию.</summary>
public static class StationAutomationSchedulePolicy
{
    public static void Validate(StationAutomationSchedule? schedule, StationCorrespondentRules? correspondents)
    {
        if (schedule is not null)
        {
            if (string.IsNullOrWhiteSpace(schedule.TimeZoneId) || schedule.TimeZoneId.Length > 256 ||
                schedule.Windows is not { Count: > 0 and <= 28 } || schedule.Windows.Any(static item =>
                    item is null || item.Days is < 1 or > 127 || item.StartMinute is < 0 or > 1439 || item.EndMinute is < 0 or > 1439))
                throw new ArgumentException("Укажите часовой пояс, дни и время каждого окна работы.");
            _ = ResolveTimeZone(schedule.TimeZoneId);
        }
        if (correspondents is not null)
        {
            if (!Enum.IsDefined(correspondents.RepeatScope)) throw new ArgumentException("Неизвестное правило повторных QSO.");
            ValidateCallsigns(correspondents.PriorityCallsigns);
            ValidateCallsigns(correspondents.ExcludedCallsigns);
            HashSet<string> excluded = correspondents.ExcludedCallsigns.Select(CallsignIdentity.NormalizeBase).ToHashSet(StringComparer.Ordinal);
            if (correspondents.PriorityCallsigns.Any(call => excluded.Contains(CallsignIdentity.NormalizeBase(call))))
                throw new ArgumentException("Один позывной не может одновременно быть в приоритете и в исключениях.");
        }
    }

    public static StationAutomationInterval? Next(StationAutomationSchedule? schedule, DateTimeOffset now)
    {
        if (schedule is null) return new(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        TimeZoneInfo zone = ResolveTimeZone(schedule.TimeZoneId);
        DateTime today = TimeZoneInfo.ConvertTime(now, zone).Date;
        List<StationAutomationInterval> intervals = [];
        // Предыдущий день нужен для ночного окна; восемь следующих покрывают любую неделю.
        for (int offset = -1; offset <= 8; offset++)
        {
            DateTime date = today.AddDays(offset);
            int bit = 1 << (((int)date.DayOfWeek + 6) % 7);
            foreach (StationAutomationWindow window in schedule.Windows)
            {
                if ((window.Days & bit) == 0) continue;
                DateTime start = date.AddMinutes(window.StartMinute);
                DateTime end = date.AddMinutes(window.EndMinute);
                if (end <= start) end = end.AddDays(1);
                DateTimeOffset opens = ToUtc(start, zone, opening: true);
                DateTimeOffset closes = ToUtc(end, zone, opening: false);
                if (closes > opens && closes > now) intervals.Add(new(opens, closes));
            }
        }
        // Пересекающиеся окна объединяются, иначе робот мог бы остановиться внутри разрешённого окна.
        StationAutomationInterval? merged = null;
        foreach (StationAutomationInterval next in intervals.OrderBy(static interval => interval.OpensAtUtc))
        {
            if (merged is null) merged = next;
            else if (next.OpensAtUtc <= merged.ClosesAtUtc)
                merged = merged with { ClosesAtUtc = next.ClosesAtUtc > merged.ClosesAtUtc ? next.ClosesAtUtc : merged.ClosesAtUtc };
            else break;
        }
        return merged;
    }

    private static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone, bool opening)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // Несуществующее время весной сдвигается к первому действительному моменту.
        for (int i = 0; zone.IsInvalidTime(local) && i < 180; i++) local = local.AddMinutes(1);
        if (zone.IsInvalidTime(local)) throw new ArgumentException("Невозможно вычислить окно в выбранном часовом поясе.");
        if (zone.IsAmbiguousTime(local))
        {
            TimeSpan[] offsets = zone.GetAmbiguousTimeOffsets(local);
            // Осенью берём узкое безопасное окно: позднее открытие, раннее закрытие.
            return new DateTimeOffset(local, opening ? offsets.Min() : offsets.Max()).ToUniversalTime();
        }
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    private static TimeZoneInfo ResolveTimeZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        { throw new ArgumentException("Выбранный часовой пояс недоступен на сервере станции."); }
    }

    private static void ValidateCallsigns(IReadOnlyList<string> values)
    {
        if (values is null || values.Count > 100) throw new ArgumentException("Допустимо не более 100 позывных в списке.");
        HashSet<string> unique = new(StringComparer.Ordinal);
        foreach (string call in values)
        {
            if (string.IsNullOrWhiteSpace(call) || call.Length > 32 || call.Any(static c => !char.IsAsciiLetterOrDigit(c) && c != '/') ||
                !call.Any(char.IsAsciiDigit) || !call.Any(char.IsAsciiLetter) || !unique.Add(CallsignIdentity.NormalizeBase(call)))
                throw new ArgumentException("Проверьте позывные: нужны буквы и цифры, без повторов и посторонних символов.");
        }
    }
}
