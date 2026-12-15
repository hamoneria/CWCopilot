using CWCopilot.Storage.Notifications;

namespace CWCopilot.Desktop.Notifications;

internal sealed class NotificationDigestAccumulator
{
    private readonly object _gate = new();
    private readonly Dictionary<NotificationEventKinds, int> _counts = [];

    public void Record(NotificationEventKinds kinds)
    {
        if (kinds.HasFlag(NotificationEventKinds.Digest))
        {
            return;
        }

        lock (_gate)
        {
            foreach (NotificationEventKinds kind in EnumerateFlags(kinds))
            {
                _counts[kind] = _counts.GetValueOrDefault(kind) + 1;
            }
        }
    }

    public IReadOnlyDictionary<NotificationEventKinds, int> Drain()
    {
        lock (_gate)
        {
            Dictionary<NotificationEventKinds, int> snapshot = new(_counts);
            _counts.Clear();
            return snapshot;
        }
    }

    public static string Format(IReadOnlyDictionary<NotificationEventKinds, int> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        return string.Join(
            Environment.NewLine,
            counts
                .OrderBy(static pair => pair.Key)
                .Select(static pair => $"{pair.Key}: {pair.Value}"));
    }

    private static IEnumerable<NotificationEventKinds> EnumerateFlags(
        NotificationEventKinds value)
    {
        foreach (NotificationEventKinds flag in Enum.GetValues<NotificationEventKinds>())
        {
            if (flag != NotificationEventKinds.None &&
                flag != NotificationEventKinds.Digest &&
                value.HasFlag(flag))
            {
                yield return flag;
            }
        }
    }
}
