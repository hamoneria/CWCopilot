namespace CWCopilot.Storage.Notifications;

[Flags]
public enum NotificationEventKinds
{
    None = 0,
    DecodedFragment = 1 << 0,
    ReceivedMessage = 1 << 1,
    CqDetected = 1 << 2,
    OwnCallsignDetected = 1 << 3,
    Transmission = 1 << 4,
    QsoStarted = 1 << 5,
    QsoCompleted = 1 << 6,
    QsoTranscript = 1 << 7,
    Warning = 1 << 8,
    EmergencyStop = 1 << 9,
    AgentDisconnected = 1 << 10,
    RadioDisconnected = 1 << 11,
    AudioDisconnected = 1 << 12,
    Digest = 1 << 13
}

public enum NotificationTransportKind
{
    Telegram,
    Max,
    Discord,
    Webhook,
    Smtp
}

public sealed record NotificationDestinationSettings(
    string Id,
    string Name,
    NotificationTransportKind Transport,
    bool Enabled,
    string Target,
    string? Topic = null,
    string? CredentialId = null,
    NotificationEventKinds Events =
        NotificationEventKinds.OwnCallsignDetected |
        NotificationEventKinds.QsoCompleted |
        NotificationEventKinds.Warning |
        NotificationEventKinds.EmergencyStop |
        NotificationEventKinds.AgentDisconnected |
        NotificationEventKinds.RadioDisconnected |
        NotificationEventKinds.AudioDisconnected,
    int MinimumIntervalSeconds = 3,
    string? Endpoint = null,
    string? SmtpUser = null,
    int SmtpPort = 587,
    bool SmtpUseTls = true);

public sealed record NotificationSettings(
    int Version = 1,
    IReadOnlyList<NotificationDestinationSettings>? Destinations = null,
    int DuplicateWindowSeconds = 30,
    int DigestIntervalMinutes = 15)
{
    public IReadOnlyList<NotificationDestinationSettings> EffectiveDestinations =>
        Destinations ?? [];
}
