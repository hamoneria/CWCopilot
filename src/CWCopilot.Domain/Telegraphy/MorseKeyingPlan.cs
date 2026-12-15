namespace CWCopilot.Domain.Telegraphy;

public sealed record MorseKeyingPlan(
    string Text,
    int WordsPerMinute,
    TimeSpan UnitDuration,
    IReadOnlyList<MorseKeyingEvent> Events,
    IReadOnlyList<CwTransmissionSegment>? Segments = null)
{
    public TimeSpan TotalDuration => TimeSpan.FromTicks(
        Events.Sum(static keyingEvent => keyingEvent.Duration.Ticks));

    public IReadOnlyList<CwTransmissionSegment> EffectiveSegments =>
        Segments ?? [new CwTransmissionSegment(Text, WordsPerMinute, TimeSpan.Zero)];
}
