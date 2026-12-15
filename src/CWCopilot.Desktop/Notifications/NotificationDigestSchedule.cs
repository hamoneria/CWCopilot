namespace CWCopilot.Desktop.Notifications;

internal sealed class NotificationDigestSchedule
{
    public DateTimeOffset NextUtc { get; private set; }

    public bool IsDue(DateTimeOffset now) => now >= NextUtc;

    public void Reset(DateTimeOffset now, int intervalMinutes)
    {
        if (intervalMinutes is < 1 or > 1440)
        {
            throw new ArgumentOutOfRangeException(nameof(intervalMinutes));
        }

        NextUtc = now.AddMinutes(intervalMinutes);
    }
}
