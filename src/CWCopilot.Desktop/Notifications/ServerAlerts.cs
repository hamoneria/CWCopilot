using System.IO;
using System.Net.Http;
using System.Threading.Channels;
using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Runtime.Notifications;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Notifications;

namespace CWCopilot.Desktop.Notifications;

/// <summary>Только явно включённые серверные оповещения. Не передаёт эфир, адреса и тексты ошибок.</summary>
internal static class ServerAlerts
{
    internal static bool Handles(NotificationEventKinds kind) => kind is NotificationEventKinds.QsoCompleted
        or NotificationEventKinds.EmergencyStop or NotificationEventKinds.RadioDisconnected
        or NotificationEventKinds.AudioDisconnected or NotificationEventKinds.Warning;

    internal static NotificationEvent? Create(AgentEvent item)
    {
        if (item.Code is "cw.low_confidence" or "cw.message_too_long") return null;
        NotificationEventKinds? kind = item.Type == AgentEventType.QsoLogged
            ? NotificationEventKinds.QsoCompleted : AgentNotificationEventClassifier.ClassifyFailure(item);
        if (kind is null) return null;
        string label = kind switch
        {
            NotificationEventKinds.QsoCompleted => UiText.Get("AlertLogged"),
            NotificationEventKinds.EmergencyStop => UiText.Get("AlertStop"),
            NotificationEventKinds.RadioDisconnected => UiText.Get("AlertCat"),
            NotificationEventKinds.AudioDisconnected => UiText.Get("AlertAudio"),
            _ => UiText.Get("AlertWarning")
        };
        return new(kind.Value, item.TimestampUtc, "CWCopilot", label,
            DeduplicationKey: kind == NotificationEventKinds.QsoCompleted ? $"qso|{item.Sequence}" : kind.ToString());
    }

    internal static async Task RunAsync(AgentEventHub events, string settingsPath, CancellationToken token)
    {
        Channel<NotificationEvent> pending = Channel.CreateBounded<NotificationEvent>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true
        });
        using NotificationSettingsStore settings = new(settingsPath);
        using HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };
        NotificationDispatcher dispatcher = new(http, new WindowsCredentialManagerStore(
            DesktopInstanceContext.CredentialPrefix("Notifications")));
        async Task DeliverAsync()
        {
            await foreach (NotificationEvent alert in pending.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                try
                {
                    using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(20));
                    NotificationSettings destinations = await settings.LoadAsync(deadline.Token).ConfigureAwait(false);
                    await dispatcher.PublishAsync(destinations, alert, deadline.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // Ошибки провайдера не должны останавливать приём или раскрывать реквизиты в логах.
                    if (token.IsCancellationRequested) return;
                }
            }
        }

        Task delivery = DeliverAsync();
        try
        {
            await foreach (AgentEvent item in events.Subscribe(token).ConfigureAwait(false))
                if (Create(item) is { } alert) pending.Writer.TryWrite(alert);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            pending.Writer.TryComplete();
            try { await delivery.ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }
}
