using System.Globalization;
using System.Net;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Notifications;
using CWCopilot.Runtime.Notifications;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Notifications;

namespace CWCopilot.UnitTests;

public sealed class NotificationTests
{
    [Fact]
    public void ServerAlertsAreOptInAndDoNotIncludePrivatePayloads()
    {
        Assert.False(new CWCopilot.Storage.Settings.LaunchProfile().ServerAlerts);
        AgentEvent item = new(7, DateTimeOffset.UnixEpoch, AgentEventType.Warning, "XX0TEST", 1,
            Code: AgentEventCodes.AudioFaulted);
        NotificationEvent alert = Assert.IsType<NotificationEvent>(ServerAlerts.Create(item));
        Assert.Equal(NotificationEventKinds.AudioDisconnected, alert.Kind);
        Assert.DoesNotContain("XX0TEST", alert.Text, StringComparison.Ordinal);
        Assert.True(ServerAlerts.Handles(alert.Kind));
        Assert.Null(ServerAlerts.Create(item with { Type = AgentEventType.CwDecoded, Code = null }));
        Assert.Equal(NotificationEventKinds.EmergencyStop, ServerAlerts.Create(item with { Type = AgentEventType.StopRequested })?.Kind);
        Assert.False(ServerAlerts.Handles(NotificationEventKinds.QsoTranscript));
    }

    [Fact]
    public async Task StoreRoundTripsMultipleDestinationsWithoutSecrets()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "notifications.json");
        using NotificationSettingsStore store = new(path);
        NotificationSettings expected = new(
            Destinations:
            [
                new(
                    "telegram-test",
                    "Test Telegram",
                    NotificationTransportKind.Telegram,
                    true,
                    "synthetic-chat",
                    CredentialId: "notification-test"),
                new(
                    "mail-test",
                    "Test mail",
                    NotificationTransportKind.Smtp,
                    false,
                    "test@example.invalid",
                    Endpoint: "smtp://mail.example.invalid")
            ]);

        await store.SaveAsync(expected);
        NotificationSettings actual = await store.LoadAsync();

        Assert.Equal(2, actual.EffectiveDestinations.Count);
        string json = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("bot-token", json, StringComparison.Ordinal);
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task WebhookDeliversSyntheticPayloadAndDeduplicates()
    {
        RecordingHandler handler = new();
        using HttpClient http = new(handler);
        NotificationDispatcher dispatcher = new(http, new MemorySecretStore());
        NotificationSettings settings = new(
            Destinations:
            [
                new(
                    "webhook-test",
                    "Test webhook",
                    NotificationTransportKind.Webhook,
                    true,
                    "test",
                    Events: NotificationEventKinds.QsoCompleted,
                    Endpoint: "https://example.invalid/cw")
            ],
            DuplicateWindowSeconds: 60);
        NotificationEvent notification = new(
            NotificationEventKinds.QsoCompleted,
            DateTimeOffset.UtcNow,
            "Synthetic QSO",
            "XX0TEST ↔ XX1TEST",
            IsSynthetic: true);

        IReadOnlyList<NotificationDeliveryResult> first =
            await dispatcher.PublishAsync(settings, notification);
        IReadOnlyList<NotificationDeliveryResult> second =
            await dispatcher.PublishAsync(settings, notification);

        Assert.True(Assert.Single(first).Delivered);
        Assert.Empty(second);
        Assert.Single(handler.Bodies);
        Assert.Contains("XX0TEST", handler.Bodies[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task MaxUsesCurrentEndpointAndRawAuthorizationHeader()
    {
        RecordingHandler handler = new();
        using HttpClient http = new(handler);
        MemorySecretStore secrets = new();
        secrets.Save("notification-max-test", "synthetic-token");
        NotificationDispatcher dispatcher = new(http, secrets);
        NotificationSettings settings = new(
            Destinations:
            [
                new(
                    "max-test",
                    "Test MAX",
                    NotificationTransportKind.Max,
                    true,
                    "chat:12345",
                    CredentialId: "notification-max-test",
                    Events: NotificationEventKinds.Warning)
            ],
            DuplicateWindowSeconds: 0);

        IReadOnlyList<NotificationDeliveryResult> result =
            await dispatcher.PublishAsync(
                settings,
                new NotificationEvent(
                    NotificationEventKinds.Warning,
                    DateTimeOffset.UtcNow,
                    "Synthetic warning",
                    "Synthetic test only.",
                    IsSynthetic: true));

        Assert.True(Assert.Single(result).Delivered);
        Assert.Equal(
            "https://platform-api2.max.ru/messages?chat_id=12345",
            Assert.Single(handler.RequestUris));
        Assert.Equal("synthetic-token", Assert.Single(handler.AuthorizationValues));
    }

    [Fact]
    public async Task TransportFailureNeverReturnsCredentialOrEndpoint()
    {
        using HttpClient http = new(new FailingHandler());
        MemorySecretStore secrets = new();
        secrets.Save("notification-secret-test", "secret-value");
        NotificationDispatcher dispatcher = new(http, secrets);
        NotificationSettings settings = new(
            Destinations:
            [
                new(
                    "telegram-failure",
                    "Failure test",
                    NotificationTransportKind.Telegram,
                    true,
                    "12345",
                    CredentialId: "notification-secret-test",
                    Events: NotificationEventKinds.Warning)
            ],
            DuplicateWindowSeconds: 0);

        NotificationDeliveryResult result = Assert.Single(
            await dispatcher.PublishAsync(
                settings,
                new NotificationEvent(
                    NotificationEventKinds.Warning,
                    DateTimeOffset.UtcNow,
                    "Synthetic",
                    "Synthetic")));

        Assert.False(result.Delivered);
        Assert.DoesNotContain("secret-value", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("api.telegram.org", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TelegramTopicIsSentAndOkFalseIsReportedWithoutCredential()
    {
        RecordingHandler handler = new(
            """{"ok":false,"description":"synthetic rejection"}""");
        using HttpClient http = new(handler);
        MemorySecretStore secrets = new();
        secrets.Save("notification-telegram-test", "synthetic-token");
        NotificationDispatcher dispatcher = new(http, secrets);
        NotificationSettings settings = new(
            Destinations:
            [
                new(
                    "telegram-test",
                    "Test Telegram",
                    NotificationTransportKind.Telegram,
                    true,
                    "-100000000001",
                    Topic: "42",
                    CredentialId: "notification-telegram-test",
                    Events: NotificationEventKinds.Warning)
            ],
            DuplicateWindowSeconds: 0);

        NotificationDeliveryResult result = Assert.Single(
            await dispatcher.PublishAsync(
                settings,
                new NotificationEvent(
                    NotificationEventKinds.Warning,
                    DateTimeOffset.UtcNow,
                    "Synthetic",
                    "Synthetic")));

        Assert.False(result.Delivered);
        Assert.Contains("\"message_thread_id\":42", Assert.Single(handler.Bodies));
        Assert.DoesNotContain("synthetic-token", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic rejection", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TelegramSuccessUsesBotEndpointChatAndTopicContract()
    {
        RecordingHandler handler = new("""{"ok":true,"result":{}}""");
        using HttpClient http = new(handler);
        MemorySecretStore secrets = new();
        secrets.Save("telegram-contract", "synthetic-token");
        NotificationDispatcher dispatcher = new(http, secrets);

        NotificationDeliveryResult result = Assert.Single(
            await dispatcher.PublishAsync(
                Settings(
                    NotificationTransportKind.Telegram,
                    target: "-100000000001",
                    topic: "42",
                    credentialId: "telegram-contract"),
                Warning("telegram-contract")));

        Assert.True(result.Delivered);
        Assert.Equal(
            "https://api.telegram.org/botsynthetic-token/sendMessage",
            Assert.Single(handler.RequestUris));
        string body = Assert.Single(handler.Bodies);
        Assert.Contains("\"chat_id\":\"-100000000001\"", body, StringComparison.Ordinal);
        Assert.Contains("\"message_thread_id\":42", body, StringComparison.Ordinal);
        Assert.Empty(handler.AuthorizationValues);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("-100000000001")]
    [InlineData("@synthetic_channel")]
    public async Task TelegramUsesSameChatContractForPersonalGroupAndChannel(
        string chatId)
    {
        RecordingHandler handler = new("""{"ok":true,"result":{}}""");
        using HttpClient http = new(handler);
        MemorySecretStore secrets = new();
        secrets.Save("telegram-chat-contract", "synthetic-token");
        NotificationDispatcher dispatcher = new(http, secrets);

        NotificationDeliveryResult result = Assert.Single(
            await dispatcher.PublishAsync(
                Settings(
                    NotificationTransportKind.Telegram,
                    target: chatId,
                    credentialId: "telegram-chat-contract"),
                Warning($"telegram-chat-{chatId}")));

        Assert.True(result.Delivered);
        Assert.Contains(
            $"\"chat_id\":\"{chatId}\"",
            Assert.Single(handler.Bodies),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task MaxUserTargetUsesUserQueryAndRawAuthorization()
    {
        RecordingHandler handler = new();
        using HttpClient http = new(handler);
        MemorySecretStore secrets = new();
        secrets.Save("max-user-contract", "synthetic-token");
        NotificationDispatcher dispatcher = new(http, secrets);

        NotificationDeliveryResult result = Assert.Single(
            await dispatcher.PublishAsync(
                Settings(
                    NotificationTransportKind.Max,
                    target: "user:12345",
                    credentialId: "max-user-contract"),
                Warning("max-user-contract")));

        Assert.True(result.Delivered);
        Assert.Equal(
            "https://platform-api2.max.ru/messages?user_id=12345",
            Assert.Single(handler.RequestUris));
        Assert.Equal("synthetic-token", Assert.Single(handler.AuthorizationValues));
    }

    [Fact]
    public async Task DiscordUsesSecretWebhookWithoutAuthorizationHeader()
    {
        RecordingHandler handler = new();
        using HttpClient http = new(handler);
        MemorySecretStore secrets = new();
        secrets.Save("discord-contract", "https://discord.example.invalid/webhook/synthetic");
        NotificationDispatcher dispatcher = new(http, secrets);

        NotificationDeliveryResult result = Assert.Single(
            await dispatcher.PublishAsync(
                Settings(
                    NotificationTransportKind.Discord,
                    target: "synthetic-channel",
                    credentialId: "discord-contract"),
                Warning("discord-contract")));

        Assert.True(result.Delivered);
        Assert.Equal(
            "https://discord.example.invalid/webhook/synthetic",
            Assert.Single(handler.RequestUris));
        Assert.Contains("\"content\":", Assert.Single(handler.Bodies), StringComparison.Ordinal);
        Assert.Empty(handler.AuthorizationValues);
    }

    [Fact]
    public async Task WebhookRequiresHttpsAndUsesBearerCredential()
    {
        RecordingHandler handler = new();
        using HttpClient http = new(handler);
        MemorySecretStore secrets = new();
        secrets.Save("webhook-contract", "synthetic-bearer");
        NotificationDispatcher dispatcher = new(http, secrets);

        NotificationDeliveryResult delivered = Assert.Single(
            await dispatcher.PublishAsync(
                Settings(
                    NotificationTransportKind.Webhook,
                    target: "synthetic-hook",
                    credentialId: "webhook-contract",
                    endpoint: "https://hooks.example.invalid/cw"),
                Warning("https-webhook")));
        NotificationDeliveryResult rejected = Assert.Single(
            await dispatcher.PublishAsync(
                Settings(
                    NotificationTransportKind.Webhook,
                    target: "synthetic-hook",
                    endpoint: "http://hooks.example.invalid/cw"),
                Warning("http-webhook")));

        Assert.True(delivered.Delivered);
        Assert.Equal("Bearer synthetic-bearer", Assert.Single(handler.AuthorizationValues));
        Assert.False(rejected.Delivered);
        Assert.Equal("Notification endpoint must use HTTPS.", rejected.Error);
        Assert.Single(handler.RequestUris);
    }

    [Fact]
    public async Task SmtpContractIsPassedToInjectableSender()
    {
        RecordingSmtpSender smtp = new();
        MemorySecretStore secrets = new();
        secrets.Save("smtp-contract", "synthetic-password");
        using HttpClient http = new(new RecordingHandler());
        NotificationDispatcher dispatcher = new(http, secrets, smtpSender: smtp);

        NotificationDeliveryResult result = Assert.Single(
            await dispatcher.PublishAsync(
                Settings(
                    NotificationTransportKind.Smtp,
                    target: "recipient@example.invalid",
                    credentialId: "smtp-contract",
                    endpoint: "smtp://mail.example.invalid",
                    smtpUser: "sender@example.invalid",
                    smtpPort: 465,
                    smtpUseTls: true),
                Warning("smtp-contract")));

        Assert.True(result.Delivered);
        SmtpNotificationMessage message = Assert.Single(smtp.Messages);
        Assert.Equal("mail.example.invalid", message.Host);
        Assert.Equal(465, message.Port);
        Assert.True(message.UseTls);
        Assert.Equal("sender@example.invalid", message.UserName);
        Assert.Equal("synthetic-password", message.Password);
        Assert.Equal("recipient@example.invalid", message.To);
    }

    [Fact]
    public async Task SmtpFailureDoesNotExposePasswordOrPrivateEndpoint()
    {
        MemorySecretStore secrets = new();
        secrets.Save("smtp-redaction", "synthetic-password");
        using HttpClient http = new(new RecordingHandler());
        NotificationDispatcher dispatcher = new(
            http,
            secrets,
            smtpSender: new FailingSmtpSender(
                "synthetic-password at mail.private.invalid"));

        NotificationDeliveryResult result = Assert.Single(
            await dispatcher.PublishAsync(
                Settings(
                    NotificationTransportKind.Smtp,
                    target: "recipient@example.invalid",
                    credentialId: "smtp-redaction",
                    endpoint: "smtp://mail.private.invalid",
                    smtpUser: "sender@example.invalid"),
                Warning("smtp-redaction")));

        Assert.False(result.Delivered);
        Assert.DoesNotContain("synthetic-password", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("mail.private.invalid", result.Error, StringComparison.Ordinal);
        Assert.Equal(
            "Notification transport failed. Check the private destination settings.",
            result.Error);
    }

    [Fact]
    public async Task EveryEventFilterIsIndependent()
    {
        RecordingHandler handler = new();
        using HttpClient http = new(handler);
        NotificationDispatcher dispatcher = new(http, new MemorySecretStore());
        NotificationEventKinds[] kinds = Enum.GetValues<NotificationEventKinds>()
            .Where(static kind => kind != NotificationEventKinds.None)
            .ToArray();
        NotificationSettings settings = new(
            Destinations: kinds
                .Select(kind => new NotificationDestinationSettings(
                    $"filter-{kind}",
                    $"Filter {kind}",
                    NotificationTransportKind.Webhook,
                    true,
                    "synthetic",
                    Events: kind,
                    MinimumIntervalSeconds: 0,
                    Endpoint: $"https://example.invalid/{kind}"))
                .ToArray(),
            DuplicateWindowSeconds: 0);

        foreach (NotificationEventKinds kind in kinds)
        {
            IReadOnlyList<NotificationDeliveryResult> results =
                await dispatcher.PublishAsync(
                    settings,
                    new NotificationEvent(
                        kind,
                        DateTimeOffset.UtcNow,
                        "Synthetic",
                        kind.ToString(),
                        DeduplicationKey: $"filter-event-{kind}",
                        IsSynthetic: true));

            NotificationDeliveryResult delivered = Assert.Single(results);
            Assert.Equal($"filter-{kind}", delivered.DestinationId);
            Assert.True(delivered.Delivered);
        }
        Assert.Equal(kinds.Length, handler.RequestUris.Count);
    }

    [Fact]
    public async Task DisabledDestinationDoesNotPerformNetworkRequest()
    {
        RecordingHandler handler = new();
        using HttpClient http = new(handler);
        NotificationDispatcher dispatcher = new(http, new MemorySecretStore());
        NotificationSettings settings = Settings(
            NotificationTransportKind.Webhook,
            target: "synthetic",
            endpoint: "https://example.invalid/disabled");
        settings = settings with
        {
            Destinations =
            [
                settings.EffectiveDestinations[0] with { Enabled = false }
            ]
        };

        Assert.Empty(await dispatcher.PublishAsync(settings, Warning("disabled")));
        Assert.Empty(handler.RequestUris);
    }

    [Fact]
    public async Task FailedDeliveryIsRetryableAndSuccessfulDeliveryIsDeduplicated()
    {
        SequenceHandler handler = new(
            HttpStatusCode.ServiceUnavailable,
            HttpStatusCode.OK);
        using HttpClient http = new(handler);
        NotificationDispatcher dispatcher = new(http, new MemorySecretStore());
        NotificationSettings settings = Settings(
            NotificationTransportKind.Webhook,
            target: "synthetic",
            endpoint: "https://example.invalid/retry",
            duplicateWindowSeconds: 60);
        NotificationEvent notification = Warning("retry-contract");

        NotificationDeliveryResult first = Assert.Single(
            await dispatcher.PublishAsync(settings, notification));
        NotificationDeliveryResult second = Assert.Single(
            await dispatcher.PublishAsync(settings, notification));
        IReadOnlyList<NotificationDeliveryResult> third =
            await dispatcher.PublishAsync(settings, notification);

        Assert.False(first.Delivered);
        Assert.True(second.Delivered);
        Assert.Empty(third);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task RateLimitIsPerDestinationAndExpires()
    {
        RecordingHandler handler = new();
        using HttpClient http = new(handler);
        AdjustableTimeProvider time = new(DateTimeOffset.Parse(
            "2026-01-01T00:00:00Z",
            CultureInfo.InvariantCulture));
        NotificationDispatcher dispatcher = new(http, new MemorySecretStore(), time);
        NotificationSettings settings = Settings(
            NotificationTransportKind.Webhook,
            target: "synthetic",
            endpoint: "https://example.invalid/rate",
            minimumIntervalSeconds: 10,
            duplicateWindowSeconds: 0);

        Assert.True(Assert.Single(
            await dispatcher.PublishAsync(settings, Warning("rate-1"))).Delivered);
        NotificationDeliveryResult limited = Assert.Single(
            await dispatcher.PublishAsync(settings, Warning("rate-2")));
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(Assert.Single(
            await dispatcher.PublishAsync(settings, Warning("rate-3"))).Delivered);

        Assert.False(limited.Delivered);
        Assert.Equal("rate_limited", limited.StatusCode);
        Assert.Equal(2, handler.RequestUris.Count);
    }

    [Fact]
    public void DigestCountsEachFlagAndDrainsAtomically()
    {
        NotificationDigestAccumulator accumulator = new();
        accumulator.Record(
            NotificationEventKinds.ReceivedMessage |
            NotificationEventKinds.CqDetected);
        accumulator.Record(NotificationEventKinds.ReceivedMessage);
        accumulator.Record(NotificationEventKinds.Digest);

        IReadOnlyDictionary<NotificationEventKinds, int> snapshot =
            accumulator.Drain();

        Assert.Equal(2, snapshot[NotificationEventKinds.ReceivedMessage]);
        Assert.Equal(1, snapshot[NotificationEventKinds.CqDetected]);
        Assert.DoesNotContain(NotificationEventKinds.Digest, snapshot.Keys);
        Assert.Contains(
            "ReceivedMessage: 2",
            NotificationDigestAccumulator.Format(snapshot),
            StringComparison.Ordinal);
        Assert.Empty(accumulator.Drain());
    }

    [Fact]
    public void DigestScheduleUsesConfiguredIntervalAndRejectsInvalidValues()
    {
        DateTimeOffset now = new(
            2026,
            1,
            1,
            0,
            0,
            0,
            TimeSpan.Zero);
        NotificationDigestSchedule schedule = new();

        schedule.Reset(now, intervalMinutes: 15);

        Assert.False(schedule.IsDue(now.AddMinutes(14)));
        Assert.True(schedule.IsDue(now.AddMinutes(15)));
        Assert.Equal(now.AddMinutes(15), schedule.NextUtc);
        Assert.Throws<ArgumentOutOfRangeException>(() => schedule.Reset(now, 0));
    }

    [Fact]
    public async Task TimeoutMalformedTelegramAndCallerCancellationAreDistinct()
    {
        MemorySecretStore secrets = new();
        secrets.Save("telegram-errors", "synthetic-token");
        NotificationSettings settings = Settings(
            NotificationTransportKind.Telegram,
            target: "12345",
            credentialId: "telegram-errors");

        using HttpClient timeoutHttp = new(new TimeoutHandler());
        NotificationDeliveryResult timeout = Assert.Single(
            await new NotificationDispatcher(timeoutHttp, secrets)
                .PublishAsync(settings, Warning("timeout")));

        using HttpClient malformedHttp = new(new RecordingHandler("not-json"));
        NotificationDeliveryResult malformed = Assert.Single(
            await new NotificationDispatcher(malformedHttp, secrets)
                .PublishAsync(settings, Warning("malformed")));

        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        using HttpClient cancelledHttp = new(new CancellationHandler());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new NotificationDispatcher(cancelledHttp, secrets)
                .PublishAsync(settings, Warning("cancelled"), cancelled.Token));

        Assert.Equal("delivery_timeout", timeout.StatusCode);
        Assert.Equal("delivery_failed", malformed.StatusCode);
        Assert.DoesNotContain("synthetic-token", malformed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SyntheticTestUsesReservedIdentitiesAndOnlyNotificationTransport()
    {
        RecordingHandler handler = new();
        using HttpClient http = new(handler);
        NotificationDispatcher dispatcher = new(http, new MemorySecretStore());
        NotificationSettings settings = new(
            Destinations:
            [
                new(
                    "synthetic-test",
                    "Synthetic test",
                    NotificationTransportKind.Webhook,
                    true,
                    "synthetic",
                    Events: NotificationEventKinds.QsoCompleted,
                    MinimumIntervalSeconds: 0,
                    Endpoint: "https://example.invalid/synthetic")
            ],
            DuplicateWindowSeconds: 0);

        NotificationDeliveryResult result = Assert.Single(
            await dispatcher.SendSyntheticTestAsync(settings));

        Assert.True(result.Delivered);
        string body = Assert.Single(handler.Bodies);
        Assert.Contains("XX0TEST", body, StringComparison.Ordinal);
        Assert.Contains("XX1TEST", body, StringComparison.Ordinal);
        Assert.Contains("\"isSynthetic\":true", body, StringComparison.Ordinal);
        Assert.Single(handler.RequestUris);
    }

    [Theory]
    [InlineData(AgentEventCodes.AudioFaulted, NotificationEventKinds.AudioDisconnected)]
    [InlineData(AgentEventCodes.AudioNotConfigured, NotificationEventKinds.AudioDisconnected)]
    [InlineData(AgentEventCodes.RadioFaulted, NotificationEventKinds.RadioDisconnected)]
    [InlineData(AgentEventCodes.RadioNotConfigured, NotificationEventKinds.RadioDisconnected)]
    [InlineData("warning", NotificationEventKinds.Warning)]
    public void FailureClassificationUsesStableCodeNotLocalizedMessage(
        string code,
        NotificationEventKinds expected)
    {
        AgentEvent agentEvent = new(
            1,
            DateTimeOffset.UtcNow,
            AgentEventType.Error,
            "Eine vollständig andere lokalisierte Meldung.",
            1,
            Code: code);

        Assert.Equal(
            expected,
            AgentNotificationEventClassifier.ClassifyFailure(agentEvent));
    }

    [Fact]
    public void TrafficClassificationUsesCwTokensWithoutSubstringFalsePositives()
    {
        NotificationEventKinds exact = CwNotificationEventClassifier.ClassifyTraffic(
            isTransmitted: false,
            "CQ CQ DE XX1TEST, XX0TEST/P K",
            "XX0TEST/P");
        NotificationEventKinds substring = CwNotificationEventClassifier.ClassifyTraffic(
            isTransmitted: false,
            "DE XX0TEST/P1 K",
            "XX0TEST/P");
        NotificationEventKinds transmitted = CwNotificationEventClassifier.ClassifyTraffic(
            isTransmitted: true,
            "CQ DE XX0TEST/P",
            "XX0TEST/P");

        Assert.True(exact.HasFlag(NotificationEventKinds.ReceivedMessage));
        Assert.True(exact.HasFlag(NotificationEventKinds.CqDetected));
        Assert.True(exact.HasFlag(NotificationEventKinds.OwnCallsignDetected));
        Assert.False(substring.HasFlag(NotificationEventKinds.OwnCallsignDetected));
        Assert.Equal(NotificationEventKinds.Transmission, transmitted);
    }

    [Fact]
    public void SettingsRejectInvalidTelegramTopicAndMaxTarget()
    {
        Assert.Throws<InvalidDataException>(() => NotificationSettingsStore.Validate(
            Settings(
                NotificationTransportKind.Telegram,
                target: "synthetic",
                topic: "not-a-topic")));
        Assert.Throws<InvalidDataException>(() => NotificationSettingsStore.Validate(
            Settings(
                NotificationTransportKind.Max,
                target: "room:123",
                credentialId: "synthetic")));
    }

    [Fact]
    public void SettingsRejectUnknownTransportAndEventFlags()
    {
        NotificationSettings unknownTransport = Settings(
            (NotificationTransportKind)999,
            target: "synthetic");
        NotificationSettings unknownEvents = new(
            Destinations:
            [
                unknownTransport.EffectiveDestinations[0] with
                {
                    Transport = NotificationTransportKind.Webhook,
                    Endpoint = "https://example.invalid/cw",
                    Events = (NotificationEventKinds)(1 << 30)
                }
            ]);

        Assert.Throws<InvalidDataException>(
            () => NotificationSettingsStore.Validate(unknownTransport));
        Assert.Throws<InvalidDataException>(
            () => NotificationSettingsStore.Validate(unknownEvents));
    }

    private static NotificationSettings Settings(
        NotificationTransportKind transport,
        string target,
        string? topic = null,
        string? credentialId = null,
        string? endpoint = null,
        string? smtpUser = null,
        int smtpPort = 587,
        bool smtpUseTls = true,
        int minimumIntervalSeconds = 0,
        int duplicateWindowSeconds = 0) =>
        new(
            Destinations:
            [
                new(
                    "contract-test",
                    "Contract test",
                    transport,
                    true,
                    target,
                    topic,
                    credentialId,
                    NotificationEventKinds.Warning,
                    minimumIntervalSeconds,
                    endpoint,
                    smtpUser,
                    smtpPort,
                    smtpUseTls)
            ],
            DuplicateWindowSeconds: duplicateWindowSeconds);

    private static NotificationEvent Warning(string deduplicationKey) =>
        new(
            NotificationEventKinds.Warning,
            DateTimeOffset.UtcNow,
            "Synthetic warning",
            "Synthetic test only.",
            DeduplicationKey: deduplicationKey,
            IsSynthetic: true);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly string? _responseBody;

        public RecordingHandler(string? responseBody = null)
        {
            _responseBody = responseBody;
        }

        public List<string> Bodies { get; } = [];
        public List<string> RequestUris { get; } = [];
        public List<string> AuthorizationValues { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            RequestUris.Add(request.RequestUri!.AbsoluteUri);
            if (request.Headers.TryGetValues("Authorization", out IEnumerable<string>? values))
            {
                AuthorizationValues.Add(Assert.Single(values));
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = _responseBody is null
                    ? null
                    : new StringContent(_responseBody)
            };
        }
    }

    private sealed class SequenceHandler(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        private readonly Queue<HttpStatusCode> _statuses = new(statuses);

        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new HttpResponseMessage(_statuses.Dequeue())
            {
                Content = new StringContent("{}")
            });
        }
    }

    private sealed class TimeoutHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new TaskCanceledException("Synthetic transport timeout.");
    }

    private sealed class CancellationHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Cancellation was not observed.");
        }
    }

    private sealed class RecordingSmtpSender : INotificationSmtpSender
    {
        public List<SmtpNotificationMessage> Messages { get; } = [];

        public Task SendAsync(
            SmtpNotificationMessage message,
            CancellationToken cancellationToken = default)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class FailingSmtpSender(string privateMessage) : INotificationSmtpSender
    {
        public Task SendAsync(
            SmtpNotificationMessage message,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(privateMessage);
    }

    private sealed class AdjustableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new HttpRequestException(
                $"Synthetic failure at {request.RequestUri}; secret-value");
    }

    private sealed class MemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _values = [];

        public void Save(string credentialId, string secret) => _values[credentialId] = secret;
        public string? Read(string credentialId) => _values.GetValueOrDefault(credentialId);
        public bool Exists(string credentialId) => _values.ContainsKey(credentialId);
        public void Delete(string credentialId) => _values.Remove(credentialId);
    }
}
