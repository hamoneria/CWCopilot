using System.Text.RegularExpressions;
using CWCopilot.Storage.Notifications;

namespace CWCopilot.Desktop.Notifications;

internal static partial class CwNotificationEventClassifier
{
    public static NotificationEventKinds ClassifyTraffic(
        bool isTransmitted,
        string text,
        string? operatorCallsign)
    {
        ArgumentNullException.ThrowIfNull(text);
        NotificationEventKinds kinds = isTransmitted
            ? NotificationEventKinds.Transmission
            : NotificationEventKinds.ReceivedMessage;
        if (isTransmitted)
        {
            return kinds;
        }

        HashSet<string> tokens = CallsignTokenRegex()
            .Matches(text.ToUpperInvariant())
            .Select(static match => match.Value)
            .ToHashSet(StringComparer.Ordinal);
        if (tokens.Contains("CQ"))
        {
            kinds |= NotificationEventKinds.CqDetected;
        }

        string normalizedCallsign = operatorCallsign?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalizedCallsign.Length > 0 && tokens.Contains(normalizedCallsign))
        {
            kinds |= NotificationEventKinds.OwnCallsignDetected;
        }

        return kinds;
    }

    [GeneratedRegex(@"[A-Z0-9]+(?:/[A-Z0-9]+)*", RegexOptions.CultureInvariant)]
    private static partial Regex CallsignTokenRegex();
}
