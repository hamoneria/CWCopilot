namespace CWCopilot.Desktop.ViewModels;

public sealed record QsoLifecycleNotification(
    DateTimeOffset TimestampUtc,
    string RemoteCallsign,
    long? FrequencyHz);
