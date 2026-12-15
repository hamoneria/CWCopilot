using CWCopilot.Agent;
using CWCopilot.AI;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;

namespace CWCopilot.UnitTests;

public sealed class AiSessionPolicyTests
{
    [Fact]
    public void ServerMessageCeilingDoesNotRaiseTheSeparateTransmitOrTimeLimits()
    {
        StationAutomationSettings settings = new(14_060_000, MaximumTotalTransmissions: 1,
            MaximumAiMessages: AgentProtocol.MaximumAutomaticTransmissionsPerSession);
        StationSessionStore.ValidateAutomation(settings);
        Assert.Throws<InvalidDataException>(() => StationSessionStore.ValidateAutomation(settings with { MaximumAiMessages = 61 }));
        Assert.Throws<InvalidDataException>(() => StationSessionStore.ValidateAutomation(settings with { MaximumTotalTransmissions = 61 }));
        Assert.Throws<InvalidDataException>(() => StationSessionStore.ValidateAutomation(settings with
        { SessionDurationSeconds = AgentProtocol.MaximumQsoRobotSessionDurationSeconds + 1 }));
    }

    private static AiReplyRequest Request => new(AiConversationMode.Chat, "XX0TEST", "XX1TEST",
        "XX0TEST DE XX1TEST TEST BK", [], [], 72);

    [Fact]
    public async Task RetriesShareSessionBudgetAndEveryAttemptIsRecordedBeforeProviderCall()
    {
        List<AiProviderAttempt> decisions = [];
        FakeProvider inner = new((request, count, _) =>
        {
            Assert.Equal(count, decisions[^1].RequestsUsed);
            Assert.Equal(512, request.MaximumOutputTokens);
            Assert.Equal("Use short friendly replies.", request.CustomInstructions);
            return count == 1 ? Task.FromException<AiProviderReply>(new AiProviderException("rate_limited", "private error", 429))
                : Task.FromResult(new AiProviderReply("TNX"));
        });
        using AiSessionPolicyProvider provider = new(inner, new("custom", "Use short friendly replies.", 2, 512, 2),
            (attempt, _) => { decisions.Add(attempt); return ValueTask.CompletedTask; });
        Assert.Equal("TNX", (await provider.GenerateReplyAsync(Request)).Body);
        AiProviderException exhausted = await Assert.ThrowsAsync<AiProviderException>(() => provider.GenerateReplyAsync(Request));
        Assert.Equal("ai_request_limit_reached", exhausted.Code);
        Assert.Equal(2, inner.Calls);
        Assert.Equal(2, provider.RequestsUsed);
        Assert.Equal(0, provider.RequestsRemaining);
        Assert.Contains(decisions, static attempt => attempt.Code == "ai_request_retry");
    }

    [Fact]
    public async Task RetryLimitStopsTransientFailuresAndNeverRetriesAuthentication()
    {
        FakeProvider transient = new((_, _, _) => Task.FromException<AiProviderReply>(
            new AiProviderException("provider_unavailable", "synthetic-private-value", 503)));
        using AiSessionPolicyProvider limited = new(transient, new(MaximumRetries: 1));
        AiProviderException error = await Assert.ThrowsAsync<AiProviderException>(() => limited.GenerateReplyAsync(Request));
        Assert.Equal(2, transient.Calls);
        Assert.Equal("provider_unavailable", error.Code);
        Assert.DoesNotContain("synthetic-private-value", error.ToString(), StringComparison.Ordinal);
        FakeProvider auth = new((_, _, _) => Task.FromException<AiProviderReply>(new AiProviderException("authentication_failed", "secret", 401)));
        using AiSessionPolicyProvider authLimited = new(auth, new(MaximumRetries: 2));
        await Assert.ThrowsAsync<AiProviderException>(() => authLimited.GenerateReplyAsync(Request));
        Assert.Equal(1, auth.Calls);
    }

    [Fact]
    public async Task CancelledGenerationAndFailedPersistenceCannotTriggerRetryOrExtraNetworkCall()
    {
        FakeProvider inner = new(async (_, _, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new("never returned");
        });
        using CancellationTokenSource cancellation = new();
        using AiSessionPolicyProvider provider = new(inner, new(MaximumRetries: 2));
        Task<AiProviderReply> pending = provider.GenerateReplyAsync(Request, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, inner.Calls);
        using AiSessionPolicyProvider saveFailure = new(inner, new(),
            (_, _) => ValueTask.FromException(new IOException("synthetic save failure")));
        await Assert.ThrowsAsync<IOException>(() => saveFailure.GenerateReplyAsync(Request));
        Assert.Equal(1, inner.Calls);
    }

    [Fact]
    public async Task FormalStyleCannotReachProviderAndUntrustedProviderCodeIsSanitized()
    {
        FakeProvider inner = new((_, _, _) => Task.FromException<AiProviderReply>(new AiProviderException("synthetic-private-code", "secret")));
        using AiSessionPolicyProvider formal = new(inner, new("formal"));
        Assert.Equal("formal_templates_only", (await Assert.ThrowsAsync<AiProviderException>(() => formal.GenerateReplyAsync(Request))).Code);
        Assert.Equal(0, inner.Calls);
        using AiSessionPolicyProvider custom = new(inner, new());
        AiRobotSession session = new(new OperatorProfile("XX0TEST"), "XX1TEST", custom);
        AiRobotStepResult result = await session.PrepareReceivedAsync(Request.ReceivedText, 20);
        Assert.Equal("provider_failure", result.Decision.Code);
        Assert.False(result.Decision.Allowed);
        Assert.DoesNotContain("synthetic-private", result.ToString(), StringComparison.Ordinal);
    }

    private sealed class FakeProvider(Func<AiReplyRequest, int, CancellationToken, Task<AiProviderReply>> generate) : IAiConversationProvider
    {
        public string ProviderId => "synthetic";
        public bool UsesNetwork => false;
        public int Calls { get; private set; }
        public Task<AiProviderReply> GenerateReplyAsync(AiReplyRequest request, CancellationToken cancellationToken = default) =>
            generate(request, ++Calls, cancellationToken);
    }
}
