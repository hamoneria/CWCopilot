using CWCopilot.Agent;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class StationAutomationScheduleTests
{
    [Fact]
    public void NightWindowUsesItsStartingWeekdayAndFindsNextWeek()
    {
        StationAutomationSchedule schedule = new("UTC", [new(1, 22 * 60, 2 * 60)]);
        StationAutomationSchedulePolicy.Validate(schedule, null);
        StationAutomationInterval night = StationAutomationSchedulePolicy.Next(schedule, new(2026, 10, 20, 1, 0, 0, TimeSpan.Zero))!;
        Assert.Equal(new DateTimeOffset(2026, 10, 19, 22, 0, 0, TimeSpan.Zero), night.OpensAtUtc);
        Assert.Equal(new DateTimeOffset(2026, 10, 20, 2, 0, 0, TimeSpan.Zero), night.ClosesAtUtc);
        StationAutomationInterval next = StationAutomationSchedulePolicy.Next(schedule, night.ClosesAtUtc)!;
        Assert.Equal(new DateTimeOffset(2026, 10, 26, 22, 0, 0, TimeSpan.Zero), next.OpensAtUtc);
    }

    [Fact]
    public void OverlappingAndAdjacentWindowsAreOneContinuousInterval()
    {
        StationAutomationSchedule schedule = new("UTC", [new(127, 600, 660), new(127, 630, 720), new(127, 720, 780)]);
        StationAutomationInterval interval = StationAutomationSchedulePolicy.Next(schedule, new(2026, 10, 19, 10, 30, 0, TimeSpan.Zero))!;
        Assert.Equal(10, interval.OpensAtUtc.Hour);
        Assert.Equal(13, interval.ClosesAtUtc.Hour);
        Assert.Equal(TimeSpan.FromHours(3), interval.ClosesAtUtc - interval.OpensAtUtc);
    }

    [Fact]
    public void DaylightSavingTransitionsUseConservativeUnambiguousBoundaries()
    {
        StationAutomationSchedule fall = new("Eastern Standard Time", [new(64, 90, 150)]);
        StationAutomationInterval repeatedHour = StationAutomationSchedulePolicy.Next(fall, new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero))!;
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 6, 30, 0, TimeSpan.Zero), repeatedHour.OpensAtUtc);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 7, 30, 0, TimeSpan.Zero), repeatedHour.ClosesAtUtc);
        StationAutomationSchedule spring = new("Eastern Standard Time", [new(64, 150, 210)]);
        StationAutomationInterval missingHour = StationAutomationSchedulePolicy.Next(spring, new(2026, 3, 8, 0, 0, 0, TimeSpan.Zero))!;
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), missingHour.OpensAtUtc);
        Assert.Equal(TimeSpan.FromMinutes(30), missingHour.ClosesAtUtc - missingHour.OpensAtUtc);
    }

    [Fact]
    public void RejectsBrokenWindowsAndContradictoryOrDuplicateCallsignLists()
    {
        Assert.Throws<ArgumentException>(() => StationAutomationSchedulePolicy.Validate(new("UTC", []), null));
        Assert.Throws<ArgumentException>(() => StationAutomationSchedulePolicy.Validate(new("UTC", [new(0, 0, 60)]), null));
        Assert.Throws<ArgumentException>(() => StationAutomationSchedulePolicy.Validate(new("missing-synthetic-zone", [new(127, 0, 0)]), null));
        Assert.Throws<ArgumentException>(() => StationAutomationSchedulePolicy.Validate(null, new(["XX1TEST"], ["XX1TEST/P"])));
        Assert.Throws<ArgumentException>(() => StationAutomationSchedulePolicy.Validate(null, new(["XX1TEST", "xx1test"], [])));
        Assert.Throws<ArgumentException>(() => StationAutomationSchedulePolicy.Validate(null, new(["invalid"], [])));
        StationAutomationSchedulePolicy.Validate(null, new(["XX1TEST", "XX2TEST"], ["XX3TEST"], RepeatQsoScope.AnyBand));
    }
}
