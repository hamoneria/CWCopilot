namespace CWCopilot.Domain.Telegraphy;

public sealed record MorseKeyingEvent(
    bool IsKeyDown,
    TimeSpan Duration);
