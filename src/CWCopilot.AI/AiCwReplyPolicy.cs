using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.AI;

public sealed record AiCwReplyPolicyOptions
{
    public int MaximumBodyCharacters { get; init; } = 72;

    public int MaximumMessageCharacters { get; init; } = 120;

    public TimeSpan MaximumDuration { get; init; } = TimeSpan.FromSeconds(45);
}

public sealed record AiCwReplyDecision(
    bool Allowed,
    string Code,
    string? NormalizedBody = null,
    string? Message = null,
    int MessageCharacters = 0,
    TimeSpan EstimatedDuration = default)
{
    public override string ToString() =>
        $"AiCwReplyDecision {{ Allowed = {Allowed}, Code = {Code}, " +
        $"MessageCharacters = {MessageCharacters}, " +
        $"EstimatedDuration = {EstimatedDuration} }}";
}

public sealed class AiCwReplyPolicy
{
    private readonly AiCwReplyPolicyOptions _options;

    public AiCwReplyPolicy(AiCwReplyPolicyOptions? options = null)
    {
        _options = options ?? new AiCwReplyPolicyOptions();
        if (_options.MaximumBodyCharacters <= 0 ||
            _options.MaximumMessageCharacters <= 0 ||
            _options.MaximumDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
    }

    public AiCwReplyDecision Evaluate(
        string body,
        string ownCallsign,
        string remoteCallsign,
        int wordsPerMinute)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return Deny("empty_reply");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(ownCallsign);
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteCallsign);
        string normalized = string.Join(
            ' ',
            body.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string normalizedOwnCallsign = ownCallsign.Trim().ToUpperInvariant();
        string normalizedRemoteCallsign = remoteCallsign.Trim().ToUpperInvariant();
        (normalized, bool envelopeRemoved) = RemoveExpectedProviderEnvelope(
            normalized,
            normalizedOwnCallsign,
            normalizedRemoteCallsign);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Deny("empty_reply");
        }

        if (normalized.Length > _options.MaximumBodyCharacters)
        {
            return Deny("body_too_long");
        }

        if (normalized.Any(static character =>
                character != ' ' && !MorseAlphabet.TryEncode(character, out _)))
        {
            return Deny("unsupported_character");
        }

        if (CqMessageParser.ContainsCallsign(normalized, normalizedOwnCallsign) ||
            CqMessageParser.ContainsCallsign(normalized, normalizedRemoteCallsign))
        {
            return Deny("callsign_in_body");
        }

        string message = $"{normalizedRemoteCallsign} DE " +
            $"{normalizedOwnCallsign} {normalized} BK";
        if (message.Length > _options.MaximumMessageCharacters)
        {
            return Deny("message_too_long");
        }

        MorseKeyingPlan plan;
        try
        {
            plan = MorseKeyingEncoder.Encode(message, wordsPerMinute);
        }
        catch (ArgumentException)
        {
            return Deny("message_not_cw_safe");
        }

        if (plan.TotalDuration > _options.MaximumDuration)
        {
            return Deny("duration_too_long");
        }

        return new AiCwReplyDecision(
            true,
            envelopeRemoved ? "allowed_envelope_normalized" : "allowed",
            normalized,
            message,
            message.Length,
            plan.TotalDuration);
    }

    private static (string Body, bool Removed) RemoveExpectedProviderEnvelope(
        string value,
        string ownCallsign,
        string remoteCallsign)
    {
        string[] tokens = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int start = 0;
        bool removed = false;

        // Some providers ignore the prompt and return the complete radio
        // envelope. Removing only the exact, locally expected prefix is safe:
        // the policy still rejects callsigns anywhere else in the body.
        if (tokens.Length >= 3 &&
            tokens[0].Equals(remoteCallsign, StringComparison.Ordinal) &&
            tokens[1].Equals("DE", StringComparison.Ordinal) &&
            tokens[2].Equals(ownCallsign, StringComparison.Ordinal))
        {
            start = 3;
            removed = true;
        }
        else if (tokens.Length >= 2 &&
                 tokens[0].Equals("DE", StringComparison.Ordinal) &&
                 tokens[1].Equals(ownCallsign, StringComparison.Ordinal))
        {
            start = 2;
            removed = true;
        }

        int end = tokens.Length;
        if (removed && end > start &&
            tokens[end - 1] is "BK" or "K")
        {
            end--;
        }

        return (string.Join(' ', tokens[start..end]), removed);
    }

    private static AiCwReplyDecision Deny(string code) => new(false, code);
}
