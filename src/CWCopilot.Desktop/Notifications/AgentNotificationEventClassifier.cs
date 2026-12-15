using CWCopilot.Contracts;
using CWCopilot.Storage.Notifications;

namespace CWCopilot.Desktop.Notifications;

internal static class AgentNotificationEventClassifier
{
    public static NotificationEventKinds? ClassifyFailure(AgentEvent agentEvent)
    {
        ArgumentNullException.ThrowIfNull(agentEvent);

        if (agentEvent.Type == AgentEventType.StopRequested ||
            string.Equals(
                agentEvent.Code,
                AgentEventCodes.For(AgentEventType.StopRequested),
                StringComparison.Ordinal))
        {
            return NotificationEventKinds.EmergencyStop;
        }

        return agentEvent.Code switch
        {
            AgentEventCodes.AudioNotConfigured or
            AgentEventCodes.AudioDisconnected or
            AgentEventCodes.AudioFaulted => NotificationEventKinds.AudioDisconnected,
            AgentEventCodes.RadioNotConfigured or
            AgentEventCodes.RadioDisconnected or
            AgentEventCodes.RadioFaulted => NotificationEventKinds.RadioDisconnected,
            _ when agentEvent.Type is AgentEventType.Warning or AgentEventType.Error =>
                NotificationEventKinds.Warning,
            _ => null
        };
    }
}
