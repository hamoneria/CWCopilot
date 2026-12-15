namespace CWCopilot.Desktop.ViewModels;

public sealed record AutomationTimelineSnapshot(
    string CurrentTitle,
    string CurrentDetail,
    string CurrentTiming,
    double CurrentProgressPercent,
    string NextTitle,
    string NextDetail,
    string NextTiming,
    string FollowingTitle,
    string FollowingDetail,
    string FollowingTiming);
