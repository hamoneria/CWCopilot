using CWCopilot.Storage.Notifications;

namespace CWCopilot.Runtime.Notifications;

public sealed record NotificationEvent(
    NotificationEventKinds Kind,
    DateTimeOffset TimestampUtc,
    string Title,
    string Text,
    string? Callsign = null,
    long? FrequencyHz = null,
    string? DeduplicationKey = null,
    bool IsSynthetic = false);

public sealed record NotificationDeliveryResult(
    string DestinationId,
    bool Delivered,
    string StatusCode,
    string? Error = null);
