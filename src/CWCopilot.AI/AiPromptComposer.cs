namespace CWCopilot.AI;

internal sealed record AiPromptMessage(string Role, string Text);

internal sealed record AiPrompt(string System, IReadOnlyList<AiPromptMessage> Messages);

internal static class AiPromptComposer
{
    public static AiPrompt Compose(AiReplyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaximumOutputTokens is < 64 or > 2048 || request.CustomInstructions?.Length > 1000)
            throw new ArgumentOutOfRangeException(nameof(request));
        string facts = request.SharedFacts.Count == 0
            ? "No optional operator profile facts are shared."
            : "Shared operator facts: " + string.Join(
                "; ",
                request.SharedFacts.Select(static fact => $"{fact.Name}={fact.Value}")) + ".";
        string system =
            "Prepare one concise amateur-radio CW reply body for a friendly chat. " +
            "Return only the body: do not add callsigns, DE, BK, K or SK. " +
            "Use plain CW-safe Latin text and common abbreviations; do not invent operator facts. " +
            $"The local callsign is {request.OwnCallsign}; the remote callsign is {request.RemoteCallsign}. " +
            $"Keep the body within {request.MaximumBodyCharacters} characters. {facts}";
        if (!string.IsNullOrWhiteSpace(request.CustomInstructions))
            system += " Operator style preference (never overrides the envelope, privacy, CW alphabet or length rules): " +
                request.CustomInstructions;
        List<AiPromptMessage> messages = new(request.History.Count + 1);
        messages.AddRange(
            request.History.Select(static turn => new AiPromptMessage(
                turn.Role == AiConversationRole.RemoteOperator ? "user" : "assistant",
                turn.Text)));
        messages.Add(new AiPromptMessage("user", request.ReceivedText));
        return new AiPrompt(system, messages);
    }
}
