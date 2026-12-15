namespace CWCopilot.AI;

public enum AiConversationMode
{
    FormalQso,
    Chat
}

public enum AiConversationRole
{
    RemoteOperator,
    LocalOperator
}

public sealed record AiConversationTurn(AiConversationRole Role, string Text)
{
    public override string ToString() =>
        $"AiConversationTurn {{ Role = {Role}, Characters = {Text?.Length ?? 0} }}";
}

public sealed record AiSharedFact(string Name, string Value)
{
    public override string ToString() =>
        $"AiSharedFact {{ Name = {Name}, Value = [redacted] }}";
}

public sealed record AiReplyRequest(
    AiConversationMode Mode,
    string OwnCallsign,
    string RemoteCallsign,
    string ReceivedText,
    IReadOnlyList<AiConversationTurn> History,
    IReadOnlyList<AiSharedFact> SharedFacts,
    int MaximumBodyCharacters,
    int MaximumOutputTokens = 128,
    string? CustomInstructions = null)
{
    public override string ToString() =>
        $"AiReplyRequest {{ Mode = {Mode}, ReceivedCharacters = " +
        $"{ReceivedText?.Length ?? 0}, HistoryTurns = {History?.Count ?? 0}, " +
        $"SharedFacts = {SharedFacts?.Count ?? 0}, " +
        $"MaximumBodyCharacters = {MaximumBodyCharacters} }}";
}

public sealed record AiProviderReply(string Body)
{
    public override string ToString() =>
        $"AiProviderReply {{ Characters = {Body?.Length ?? 0} }}";
}

public interface IAiConversationProvider
{
    string ProviderId { get; }

    bool UsesNetwork { get; }

    Task<AiProviderReply> GenerateReplyAsync(
        AiReplyRequest request,
        CancellationToken cancellationToken = default);
}
