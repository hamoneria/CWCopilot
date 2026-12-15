using CWCopilot.AI;
using CWCopilot.Domain.Operators;

namespace CWCopilot.UnitTests;

public sealed class AiRobotSessionTests
{
    [Fact]
    public async Task ForeignRecipientMentioningLocalCallNeverReachesProviderButCorrectRepeatDoes()
    {
        RecordingProvider provider = new("TNX FER CALL");
        AiRobotSession session = CreateSession(provider);
        AiRobotStepResult ignored = await session.ProcessReceivedAsync("XX2TEST DE XX1TEST QSO XX0TEST BK", 20);
        Assert.Equal("not_addressed_to_session", ignored.Decision.Code);
        Assert.False(ignored.Audit.ProviderCalled);
        Assert.Empty(provider.Requests);
        AiRobotStepResult reply = await session.ProcessReceivedAsync("XX0TEST DE XX1TEST HELLO BK", 20);
        Assert.True(reply.Decision.Allowed);
        Assert.Equal("XX1TEST DE XX0TEST TNX FER CALL BK", reply.Decision.Message);
        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task SwitchingToAiRetainsConfirmedConversationHistory()
    {
        RecordingProvider provider = new("TNX FER RPRT");
        AiRobotSession session = CreateSession(provider);
        session.ImportHistory([
            new(AiConversationRole.RemoteOperator, "XX0TEST DE XX1TEST RST 579 BK"),
            new(AiConversationRole.LocalOperator, "XX1TEST DE XX0TEST RST 599 BK")]);
        await session.PrepareReceivedAsync("XX0TEST DE XX1TEST WX BK", 20);
        Assert.Equal(2, Assert.Single(provider.Requests).History.Count);
        Assert.Contains(provider.Requests[0].History, turn => turn.Text.Contains("579", StringComparison.Ordinal));
    }
    [Fact]
    public async Task DoesNotCallProviderForMessageOutsideSession()
    {
        RecordingProvider provider = new("TNX FER CALL");
        AiRobotSession session = CreateSession(provider);

        AiRobotStepResult result = await session.ProcessReceivedAsync(
            "XX0TEST DE XX2TEST HELLO BK",
            20);

        Assert.False(result.Audit.ProviderCalled);
        Assert.Equal("not_addressed_to_session", result.Decision.Code);
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task GeneralCqRequiresExplicitSessionOptIn()
    {
        RecordingProvider provider = new("TNX FER CALL");
        AiRobotSession session = CreateSession(provider);

        AiRobotStepResult result = await session.ProcessReceivedAsync(
            "CQ CQ DE XX1TEST K",
            20);

        Assert.False(result.Decision.Allowed);
        Assert.Equal("not_addressed_to_session", result.Decision.Code);
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task ExplicitRobotOptInCanAnswerSelectedRemoteGeneralCq()
    {
        RecordingProvider provider = new("TNX FER CALL");
        AiRobotSession session = CreateSession(
            provider,
            new AiRobotSessionOptions { AcceptGeneralCqFromRemote = true });

        AiRobotStepResult result = await session.ProcessReceivedAsync(
            "CQ CQ DE XX1TEST K",
            20);

        Assert.True(result.Decision.Allowed);
        Assert.Equal("XX1TEST DE XX0TEST TNX FER CALL BK", result.Decision.Message);
        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task SharesOnlyExplicitlyAllowedProfileFacts()
    {
        RecordingProvider provider = new("TNX FER CALL");
        OperatorProfile profile = new(
            "XX0TEST",
            "TESTOP",
            "TESTVILLE",
            "AA00AA",
            "TESTLAND",
            "TESTCITY");
        AiRobotSession session = new(
            profile,
            "XX1TEST",
            provider,
            new AiOperatorDisclosure(ShareName: true, ShareLocator: true));

        AiRobotStepResult result = await session.ProcessReceivedAsync(
            "XX0TEST DE XX1TEST HELLO BK",
            20);

        Assert.True(result.Decision.Allowed);
        AiReplyRequest request = Assert.Single(provider.Requests);
        Assert.Equal(["name", "locator"], request.SharedFacts.Select(static fact => fact.Name));
        Assert.DoesNotContain(request.SharedFacts, static fact => fact.Name == "qth");
        Assert.Equal(2, result.Audit.SharedFacts);
    }

    [Fact]
    public async Task KeepsBoundedConversationHistory()
    {
        RecordingProvider provider = new("TNX FER CALL");
        AiRobotSession session = CreateSession(
            provider,
            new AiRobotSessionOptions { MaximumHistoryTurns = 2 });

        await session.ProcessReceivedAsync("XX0TEST DE XX1TEST HELLO BK", 20);
        AiRobotStepResult second = await session.ProcessReceivedAsync(
            "XX0TEST DE XX1TEST RIG BK",
            20);

        Assert.Equal(2, second.Audit.HistoryTurns);
        Assert.Equal(2, provider.Requests.Count);
        Assert.Equal(2, provider.Requests[1].History.Count);
    }

    [Fact]
    public async Task PreparedReplyEntersImmutableHistoryOnlyAfterConfirmedSend()
    {
        RecordingProvider provider = new("TNX FER CALL");
        AiRobotSession session = CreateSession(provider);

        AiRobotStepResult first = await session.PrepareReceivedAsync(
            "XX0TEST DE XX1TEST HELLO BK",
            20);
        Assert.Empty(provider.Requests[0].History);

        session.ConfirmSent("XX0TEST DE XX1TEST HELLO BK", first);
        await session.PrepareReceivedAsync("XX0TEST DE XX1TEST RIG BK", 20);

        Assert.Empty(provider.Requests[0].History);
        Assert.Equal(2, provider.Requests[1].History.Count);
    }

    [Fact]
    public async Task ProviderFailureCannotProduceTransmitText()
    {
        AiRobotSession session = CreateSession(new FailingProvider());

        AiRobotStepResult result = await session.ProcessReceivedAsync(
            "XX0TEST DE XX1TEST HELLO BK",
            20);

        Assert.False(result.Decision.Allowed);
        Assert.Equal("provider_failure", result.Decision.Code);
        Assert.Null(result.Decision.Message);
    }

    [Fact]
    public async Task OfflineProviderIsDeterministicAndUsesNoNetwork()
    {
        OfflineDeterministicAiProvider provider = new();
        AiRobotSession session = CreateSession(provider);

        AiRobotStepResult result = await session.ProcessReceivedAsync(
            "XX0TEST DE XX1TEST WX BK",
            20);

        Assert.True(result.Decision.Allowed);
        Assert.False(result.Audit.ProviderUsesNetwork);
        Assert.Equal("offline-deterministic", result.Audit.ProviderId);
        Assert.Equal("WX HR FINE", result.Decision.NormalizedBody);
    }

    [Fact]
    public void FormalQsoUsesDeterministicAssistantWithoutProvider()
    {
        RecordingProvider provider = new("PROVIDER MUST NOT RUN");
        OperatorProfile profile = new("XX0TEST");
        AiRobotConversationCoordinator coordinator = new(
            profile,
            new AiRobotSession(profile, "XX1TEST", provider));

        var suggestion = coordinator.ProcessFormalReceived("CQ DE XX1TEST K");

        Assert.NotNull(suggestion);
        Assert.Empty(provider.Requests);
        Assert.Contains("XX1TEST DE XX0TEST", suggestion.Text, StringComparison.Ordinal);
    }

    private static AiRobotSession CreateSession(
        IAiConversationProvider provider,
        AiRobotSessionOptions? options = null) =>
        new(
            new OperatorProfile("XX0TEST"),
            "XX1TEST",
            provider,
            options: options);

    private sealed class RecordingProvider(string body) : IAiConversationProvider
    {
        public List<AiReplyRequest> Requests { get; } = [];

        public string ProviderId => "test-recording";

        public bool UsesNetwork => false;

        public Task<AiProviderReply> GenerateReplyAsync(
            AiReplyRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(new AiProviderReply(body));
        }
    }

    private sealed class FailingProvider : IAiConversationProvider
    {
        public string ProviderId => "test-failing";

        public bool UsesNetwork => false;

        public Task<AiProviderReply> GenerateReplyAsync(
            AiReplyRequest request,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Synthetic provider failure.");
    }
}
