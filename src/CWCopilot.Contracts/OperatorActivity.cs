namespace CWCopilot.Contracts;

public sealed record OperatorActivity(string DraftText, string QsoPhase, string Explanation,
    string NextAction, string Correspondent, bool IsTransmitting, int WordsPerMinute,
    DateTimeOffset UpdatedAtUtc = default,
    OperatorPresentation? Presentation = null);

public sealed record OperatorQsoTimelineRow(string Label, string Text, string Color);

public sealed record OperatorTrafficSummary(DateTimeOffset Timestamp, bool IsReceived, string Text,
    string? Details = null, double? WordsPerMinute = null, long? FrequencyHz = null);

public sealed record OperatorTransmitPresentation(string State, string LiveState,
    string TextCompleted, string TextCurrent, string TextPending,
    string MorseCompleted, string MorseCurrent, string MorsePending,
    string ProgressTime, double ProgressPercent);

public sealed record OperatorAutomationPresentation(string CurrentTitle, string CurrentDetail,
    string CurrentTiming, double CurrentProgressPercent, string NextTitle, string NextDetail,
    string NextTiming, string FollowingTitle, string FollowingDetail, string FollowingTiming);

public sealed record OperatorPresentation(AgentRunMode RunMode, string TimelineTitle,
    IReadOnlyList<OperatorQsoTimelineRow> TimelineRows, bool IsCompleted,
    string CompletionTitle, string CompletionDetail,
    OperatorTransmitPresentation Transmission, OperatorAutomationPresentation Automation,
    IReadOnlyList<OperatorTrafficSummary>? Traffic = null);
