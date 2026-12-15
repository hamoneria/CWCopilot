namespace CWCopilot.AI;

public sealed class OfflineDeterministicAiProvider : IAiConversationProvider
{
    public string ProviderId => "offline-deterministic";

    public bool UsesNetwork => false;

    public Task<AiProviderReply> GenerateReplyAsync(
        AiReplyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        string body = ContainsToken(request.ReceivedText, "WX")
            ? "WX HR FINE"
            : ContainsToken(request.ReceivedText, "RIG")
                ? "RIG TEST RADIO"
                : "TNX FER CALL";
        return Task.FromResult(new AiProviderReply(body));
    }

    private static bool ContainsToken(string text, string token) =>
        text.ToUpperInvariant()
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Contains(token, StringComparer.Ordinal);
}
