namespace CWCopilot.Domain.Telegraphy;

public sealed record CwTransmissionSegment(
    string Text,
    int WordsPerMinute,
    TimeSpan PauseAfter);
