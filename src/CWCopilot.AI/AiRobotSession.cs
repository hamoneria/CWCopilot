using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;

namespace CWCopilot.AI;

public sealed record AiRobotSessionOptions
{
    public int MaximumHistoryTurns { get; init; } = 6;

    public int MaximumHistoryCharacters { get; init; } = 1_200;

    public int MaximumReceivedCharacters { get; init; } = 300;

    public TimeSpan ProviderTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public bool AcceptGeneralCqFromRemote { get; init; }
}

public sealed record AiRobotAuditEvent(
    long Sequence,
    string ProviderId,
    bool ProviderUsesNetwork,
    bool ProviderCalled,
    int ReceivedCharacters,
    int ReplyCharacters,
    int HistoryTurns,
    int SharedFacts,
    string DecisionCode,
    int MessageCharacters,
    TimeSpan EstimatedDuration);

public sealed record AiRobotStepResult(
    AiCwReplyDecision Decision,
    AiRobotAuditEvent Audit);

public sealed class AiRobotSession
{
    private readonly OperatorProfile _operatorProfile;
    private readonly string _remoteCallsign;
    private readonly IAiConversationProvider _provider;
    private readonly AiOperatorDisclosure _disclosure;
    private readonly AiCwReplyPolicy _replyPolicy;
    private readonly AiRobotSessionOptions _options;
    private readonly List<AiConversationTurn> _history = [];
    private long _sequence;

    public AiRobotSession(
        OperatorProfile operatorProfile,
        string remoteCallsign,
        IAiConversationProvider provider,
        AiOperatorDisclosure? disclosure = null,
        AiCwReplyPolicy? replyPolicy = null,
        AiRobotSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(operatorProfile);
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteCallsign);
        ArgumentNullException.ThrowIfNull(provider);
        _operatorProfile = operatorProfile;
        _remoteCallsign = remoteCallsign.Trim().ToUpperInvariant();
        _provider = provider;
        _disclosure = disclosure ?? new AiOperatorDisclosure();
        _replyPolicy = replyPolicy ?? new AiCwReplyPolicy();
        _options = options ?? new AiRobotSessionOptions();
        if (_options.MaximumHistoryTurns <= 0 ||
            _options.MaximumHistoryCharacters <= 0 ||
            _options.MaximumReceivedCharacters <= 0 ||
            _options.ProviderTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
    }

    public async Task<AiRobotStepResult> ProcessReceivedAsync(
        string receivedText,
        int wordsPerMinute,
        CancellationToken cancellationToken = default) =>
        await ProcessReceivedCoreAsync(
                receivedText,
                wordsPerMinute,
                commitAllowedReply: true,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public void ImportHistory(IEnumerable<AiConversationTurn> turns)
    {
        foreach (AiConversationTurn turn in turns)
            AddHistory(turn);
    }

    public async Task<AiRobotStepResult> PrepareReceivedAsync(
        string receivedText,
        int wordsPerMinute,
        CancellationToken cancellationToken = default) =>
        await ProcessReceivedCoreAsync(
                receivedText,
                wordsPerMinute,
                commitAllowedReply: false,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public void ConfirmSent(string receivedText, AiRobotStepResult prepared)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(receivedText);
        ArgumentNullException.ThrowIfNull(prepared);
        if (!prepared.Decision.Allowed || prepared.Decision.NormalizedBody is null)
        {
            throw new InvalidOperationException(
                "An AI reply that was not allowed cannot be confirmed.");
        }

        string received = NormalizeReceived(receivedText);
        AddHistory(new AiConversationTurn(AiConversationRole.RemoteOperator, received));
        AddHistory(new AiConversationTurn(
            AiConversationRole.LocalOperator,
            prepared.Decision.NormalizedBody));
    }

    private async Task<AiRobotStepResult> ProcessReceivedCoreAsync(
        string receivedText,
        int wordsPerMinute,
        bool commitAllowedReply,
        CancellationToken cancellationToken)
    {
        long sequence = Interlocked.Increment(ref _sequence);
        if (string.IsNullOrWhiteSpace(receivedText))
        {
            return Audit(sequence, false, 0, 0, 0, new AiCwReplyDecision(false, "empty_received"));
        }

        string received = NormalizeReceived(receivedText);
        if (received.Length > _options.MaximumReceivedCharacters)
        {
            return Audit(sequence, false, received.Length, 0, 0, new AiCwReplyDecision(false, "received_too_long"));
        }

        bool directlyAddressed =
            CqMessageParser.TryGetRemoteStation(received, _operatorProfile.Callsign, out string? sender) &&
            string.Equals(sender, _remoteCallsign, StringComparison.OrdinalIgnoreCase);
        bool acceptedGeneralCq = _options.AcceptGeneralCqFromRemote &&
            CqMessageParser.TryGetCallingStation(received, out string? callingStation) &&
            string.Equals(callingStation, _remoteCallsign, StringComparison.OrdinalIgnoreCase);
        if (!directlyAddressed && !acceptedGeneralCq)
        {
            return Audit(sequence, false, received.Length, 0, 0, new AiCwReplyDecision(false, "not_addressed_to_session"));
        }

        IReadOnlyList<AiSharedFact> sharedFacts = _disclosure.SelectFacts(_operatorProfile);
        AiReplyRequest request = new(
            AiConversationMode.Chat,
            _operatorProfile.Callsign,
            _remoteCallsign,
            received,
            _history.ToArray(),
            sharedFacts,
            72);

        AiProviderReply reply;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.ProviderTimeout);
        try
        {
            reply = await _provider.GenerateReplyAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Audit(sequence, true, received.Length, 0, sharedFacts.Count, new AiCwReplyDecision(false, "provider_timeout"));
        }
        catch (AiProviderException exception)
        {
            return Audit(sequence, true, received.Length, 0, sharedFacts.Count,
                new AiCwReplyDecision(false, AiSessionPolicyProvider.SafeCode(exception.Code)));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Audit(sequence, true, received.Length, 0, sharedFacts.Count, new AiCwReplyDecision(false, "provider_failure"));
        }

        AiCwReplyDecision decision = _replyPolicy.Evaluate(
            reply.Body,
            _operatorProfile.Callsign,
            _remoteCallsign,
            wordsPerMinute);
        if (decision.Allowed && commitAllowedReply)
        {
            AddHistory(new AiConversationTurn(AiConversationRole.RemoteOperator, received));
            AddHistory(new AiConversationTurn(AiConversationRole.LocalOperator, decision.NormalizedBody!));
        }

        return Audit(
            sequence,
            true,
            received.Length,
            decision.NormalizedBody?.Length ?? 0,
            sharedFacts.Count,
            decision);
    }

    private static string NormalizeReceived(string receivedText) =>
        string.Join(
            ' ',
            receivedText.ToUpperInvariant().Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries));

    private void AddHistory(AiConversationTurn turn)
    {
        _history.Add(turn);
        while (_history.Count > _options.MaximumHistoryTurns ||
               _history.Sum(static item => item.Text.Length) > _options.MaximumHistoryCharacters)
        {
            _history.RemoveAt(0);
        }
    }

    private AiRobotStepResult Audit(
        long sequence,
        bool providerCalled,
        int receivedCharacters,
        int replyCharacters,
        int sharedFacts,
        AiCwReplyDecision decision) =>
        new(
            decision,
            new AiRobotAuditEvent(
                sequence,
                _provider.ProviderId,
                _provider.UsesNetwork,
                providerCalled,
                receivedCharacters,
                replyCharacters,
                _history.Count,
                sharedFacts,
                decision.Code,
                decision.MessageCharacters,
                decision.EstimatedDuration));
}
