using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Notifications;

namespace CWCopilot.Runtime.Notifications;

public sealed class NotificationDispatcher(
    HttpClient httpClient,
    ISecretStore secretStore,
    TimeProvider? timeProvider = null,
    INotificationSmtpSender? smtpSender = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly INotificationSmtpSender _smtpSender =
        smtpSender ?? new SmtpNotificationSender();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastDelivery = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _deduplication = new();

    public async Task<IReadOnlyList<NotificationDeliveryResult>> PublishAsync(
        NotificationSettings settings,
        NotificationEvent notification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(notification);
        settings = NotificationSettingsStore.Validate(settings);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        string notificationDeduplicationKey = notification.DeduplicationKey ??
            $"{notification.Kind}|{notification.Callsign}|{notification.Text}";
        PurgeOldEntries(now, settings.DuplicateWindowSeconds);

        List<NotificationDeliveryResult> results = [];
        foreach (NotificationDestinationSettings destination in settings.EffectiveDestinations)
        {
            if (!destination.Enabled || (destination.Events & notification.Kind) == 0)
            {
                continue;
            }

            string destinationDeduplicationKey =
                $"{destination.Id}|{notificationDeduplicationKey}";
            if (_deduplication.TryGetValue(
                    destinationDeduplicationKey,
                    out DateTimeOffset duplicateAt) &&
                now - duplicateAt <
                TimeSpan.FromSeconds(settings.DuplicateWindowSeconds))
            {
                continue;
            }

            if (_lastDelivery.TryGetValue(destination.Id, out DateTimeOffset last) &&
                now - last < TimeSpan.FromSeconds(destination.MinimumIntervalSeconds))
            {
                results.Add(new(destination.Id, false, "rate_limited"));
                continue;
            }

            try
            {
                await SendAsync(destination, notification, cancellationToken).ConfigureAwait(false);
                _lastDelivery[destination.Id] = now;
                _deduplication[destinationDeduplicationKey] = now;
                results.Add(new(destination.Id, true, "delivered"));
            }
            catch (Exception exception) when (exception is HttpRequestException or
                SmtpException or InvalidOperationException or JsonException or
                FormatException or ArgumentException)
            {
                results.Add(new(
                    destination.Id,
                    false,
                    "delivery_failed",
                    SafeTransportError(exception)));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                results.Add(new(
                    destination.Id,
                    false,
                    "delivery_timeout",
                    "Notification transport timed out."));
            }
        }

        return results;
    }

    public Task<IReadOnlyList<NotificationDeliveryResult>> SendSyntheticTestAsync(
        NotificationSettings settings,
        CancellationToken cancellationToken = default) =>
        PublishAsync(
            settings with { DuplicateWindowSeconds = 0 },
            new NotificationEvent(
                NotificationEventKinds.QsoCompleted,
                _timeProvider.GetUtcNow(),
                "CWCopilot test",
                "Synthetic QSO completed: XX0TEST ↔ XX1TEST, 14.050 MHz.",
                "XX1TEST",
                14_050_000,
                $"test-{Guid.NewGuid():N}",
                IsSynthetic: true),
            cancellationToken);

    private async Task SendAsync(
        NotificationDestinationSettings destination,
        NotificationEvent notification,
        CancellationToken cancellationToken)
    {
        string text = Format(notification);
        switch (destination.Transport)
        {
            case NotificationTransportKind.Telegram:
                await SendTelegramAsync(destination, text, cancellationToken).ConfigureAwait(false);
                break;
            case NotificationTransportKind.Max:
                await SendMaxAsync(destination, text, cancellationToken).ConfigureAwait(false);
                break;
            case NotificationTransportKind.Discord:
                await SendJsonAsync(
                        ValidateHttps(RequiredSecret(destination)),
                        new { content = text },
                        authorizationToken: null,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;
            case NotificationTransportKind.Webhook:
                await SendJsonAsync(
                        ValidateHttps(RequiredEndpoint(destination)),
                        new
                        {
                            event_kind = notification.Kind.ToString(),
                            timestamp_utc = notification.TimestampUtc,
                            notification.Title,
                            notification.Text,
                            notification.Callsign,
                            notification.FrequencyHz,
                            notification.IsSynthetic
                        },
                        ReadSecret(destination),
                        cancellationToken,
                        authorizationScheme: "Bearer")
                    .ConfigureAwait(false);
                break;
            case NotificationTransportKind.Smtp:
                await SendSmtpAsync(destination, notification, cancellationToken)
                    .ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException("Unsupported notification transport.");
        }
    }

    private async Task SendTelegramAsync(
        NotificationDestinationSettings destination,
        string text,
        CancellationToken cancellationToken)
    {
        string token = RequiredSecret(destination);
        Uri endpoint = ValidateHttps(
            destination.Endpoint ?? $"https://api.telegram.org/bot{token}/sendMessage");
        Dictionary<string, object> body = new()
        {
            ["chat_id"] = destination.Target,
            ["text"] = text,
            ["disable_web_page_preview"] = true
        };
        if (int.TryParse(destination.Topic, CultureInfo.InvariantCulture, out int topic))
        {
            body["message_thread_id"] = topic;
        }
        await SendJsonAsync(
                endpoint,
                body,
                authorizationToken: null,
                cancellationToken,
                validateTelegramEnvelope: true)
            .ConfigureAwait(false);
    }

    private async Task SendMaxAsync(
        NotificationDestinationSettings destination,
        string text,
        CancellationToken cancellationToken)
    {
        string token = RequiredSecret(destination);
        Uri baseUri = ValidateHttps(
            destination.Endpoint ?? "https://platform-api2.max.ru/messages");
        string targetKey = destination.Target.StartsWith("user:", StringComparison.OrdinalIgnoreCase)
            ? "user_id"
            : "chat_id";
        string target = destination.Target.Contains(':')
            ? destination.Target[(destination.Target.IndexOf(':') + 1)..]
            : destination.Target;
        UriBuilder builder = new(baseUri);
        string query = $"{targetKey}={Uri.EscapeDataString(target)}";
        builder.Query = query;
        await SendJsonAsync(
                builder.Uri,
                new { text },
                token,
                cancellationToken,
                authorizationScheme: null)
            .ConfigureAwait(false);
    }

    private async Task SendJsonAsync(
        Uri endpoint,
        object body,
        string? authorizationToken,
        CancellationToken cancellationToken,
        string? authorizationScheme = "Bearer",
        bool validateTelegramEnvelope = false)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(body)
        };
        if (!string.IsNullOrWhiteSpace(authorizationToken))
        {
            if (string.IsNullOrWhiteSpace(authorizationScheme))
            {
                request.Headers.TryAddWithoutValidation("Authorization", authorizationToken);
            }
            else
            {
                request.Headers.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue(
                        authorizationScheme,
                        authorizationToken);
            }
        }
        using HttpResponseMessage response = await httpClient
            .SendAsync(request, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (validateTelegramEnvelope)
        {
            await ValidateTelegramResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task ValidateTelegramResponseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await using Stream content = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using JsonDocument document = await JsonDocument
            .ParseAsync(content, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("ok", out JsonElement ok) ||
            ok.ValueKind != JsonValueKind.True)
        {
            throw new InvalidOperationException(
                "Telegram rejected the notification request.");
        }
    }

    private async Task SendSmtpAsync(
        NotificationDestinationSettings destination,
        NotificationEvent notification,
        CancellationToken cancellationToken)
    {
        Uri endpoint = RequiredEndpoint(destination);
        if (!endpoint.Scheme.Equals("smtp", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("SMTP endpoint must use smtp://.");
        }
        string? password = ReadSecret(destination);
        await _smtpSender.SendAsync(
                new SmtpNotificationMessage(
                    endpoint.Host,
                    destination.SmtpPort,
                    destination.SmtpUseTls,
                    destination.SmtpUser,
                    password,
                    destination.SmtpUser ?? "cwcopilot@localhost",
                    destination.Target,
                    notification.Title,
                    Format(notification)),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private string? ReadSecret(NotificationDestinationSettings destination) =>
        string.IsNullOrWhiteSpace(destination.CredentialId)
            ? null
            : secretStore.Read(destination.CredentialId);

    private string RequiredSecret(NotificationDestinationSettings destination) =>
        ReadSecret(destination) is { Length: > 0 } secret
            ? secret
            : throw new InvalidOperationException("Notification credential is not configured.");

    private static Uri RequiredEndpoint(NotificationDestinationSettings destination) =>
        Uri.TryCreate(destination.Endpoint, UriKind.Absolute, out Uri? endpoint)
            ? endpoint
            : throw new InvalidOperationException("Notification endpoint is invalid.");

    private static Uri ValidateHttps(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(uri.UserInfo)
            ? uri
            : throw new InvalidOperationException("Notification endpoint must use HTTPS.");

    private static Uri ValidateHttps(Uri endpoint) =>
        endpoint.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(endpoint.UserInfo)
            ? endpoint
            : throw new InvalidOperationException("Notification endpoint must use HTTPS.");

    private static string Format(NotificationEvent notification)
    {
        string frequency = notification.FrequencyHz is null
            ? string.Empty
            : $"\n{notification.FrequencyHz.Value / 1_000_000d:0.000000} MHz";
        return $"{notification.Title}\n{notification.Text}{frequency}";
    }

    private void PurgeOldEntries(DateTimeOffset now, int duplicateWindowSeconds)
    {
        DateTimeOffset threshold = now - TimeSpan.FromSeconds(
            Math.Max(duplicateWindowSeconds * 2, 60));
        foreach ((string key, DateTimeOffset value) in _deduplication)
        {
            if (value < threshold)
            {
                _deduplication.TryRemove(key, out _);
            }
        }
    }

    private static string SafeTransportError(Exception exception) =>
        exception is HttpRequestException { StatusCode: not null } http
            ? $"Notification endpoint returned HTTP {(int)http.StatusCode.Value}."
            : exception is InvalidOperationException invalid
                ? SafeInvalidOperationMessage(invalid.Message)
                : "Notification transport failed. Check the private destination settings.";

    private static string SafeInvalidOperationMessage(string message) => message switch
    {
        "Notification credential is not configured." => message,
        "Notification endpoint is invalid." => message,
        "Notification endpoint must use HTTPS." => message,
        "Telegram rejected the notification request." => message,
        "SMTP endpoint must use smtp://." => message,
        "Unsupported notification transport." => message,
        _ => "Notification transport failed. Check the private destination settings."
    };
}

public sealed record SmtpNotificationMessage(
    string Host,
    int Port,
    bool UseTls,
    string? UserName,
    string? Password,
    string From,
    string To,
    string Subject,
    string Body);

public interface INotificationSmtpSender
{
    Task SendAsync(
        SmtpNotificationMessage message,
        CancellationToken cancellationToken = default);
}

internal sealed class SmtpNotificationSender : INotificationSmtpSender
{
    public async Task SendAsync(
        SmtpNotificationMessage message,
        CancellationToken cancellationToken = default)
    {
        using SmtpClient client = new(message.Host, message.Port)
        {
            EnableSsl = message.UseTls,
            DeliveryMethod = SmtpDeliveryMethod.Network
        };
        if (!string.IsNullOrWhiteSpace(message.UserName))
        {
            client.Credentials = new NetworkCredential(message.UserName, message.Password);
        }
        using MailMessage mail = new(
            message.From,
            message.To,
            message.Subject,
            message.Body);
        await client.SendMailAsync(mail, cancellationToken).ConfigureAwait(false);
    }
}
