using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Application.Qso;

public sealed class QsoRobotDryRunSession
{
    private readonly StandardQsoAssistant _assistant;
    private readonly QsoRobotSafetyPolicy _policy;
    private readonly long _frequencyHz;
    private readonly int _rfPowerLevel;
    private readonly int _wordsPerMinute;
    private readonly DateTimeOffset _startedAtUtc;
    private readonly List<QsoRobotDryRunEvent> _audit = [];
    private int _transmissionAttempts;
    private bool _stopRequested;

    public QsoRobotDryRunSession(
        OperatorProfile operatorProfile,
        QsoRobotSafetyPolicy policy,
        long frequencyHz,
        int rfPowerLevel,
        int wordsPerMinute,
        DateTimeOffset startedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(operatorProfile);
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        if (wordsPerMinute is < 6 or > 48)
        {
            throw new ArgumentOutOfRangeException(nameof(wordsPerMinute));
        }

        _assistant = new StandardQsoAssistant(operatorProfile);
        _frequencyHz = frequencyHz;
        _rfPowerLevel = rfPowerLevel;
        _wordsPerMinute = wordsPerMinute;
        _startedAtUtc = startedAtUtc.ToUniversalTime();
    }

    public QsoPhase Phase => _assistant.Phase;

    public IReadOnlyList<QsoRobotDryRunEvent> Audit => _audit.AsReadOnly();

    public void RequestStop() => _stopRequested = true;

    public QsoRobotDryRunEvent ProcessReceived(string receivedText, DateTimeOffset receivedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(receivedText);
        DateTimeOffset evaluatedAtUtc = receivedAtUtc.ToUniversalTime();
        QsoPhase phaseBefore = _assistant.Phase;
        QsoSuggestion? suggestion = _assistant.ProcessReceived(receivedText);
        if (suggestion is null)
        {
            return AddEvent(
                phaseBefore,
                suggestionKind: null,
                messageCharacters: 0,
                estimatedDuration: TimeSpan.Zero,
                new QsoRobotPolicyDecision(
                    false,
                    "no_action",
                    "The received text does not require a reply in the current QSO phase.",
                    evaluatedAtUtc));
        }

        MorseKeyingPlan plan = MorseKeyingEncoder.Encode(suggestion.Text, _wordsPerMinute);
        QsoRobotPolicyDecision decision = _policy.Evaluate(
            new QsoRobotTransmitContext(
                evaluatedAtUtc,
                _frequencyHz,
                _rfPowerLevel,
                plan.Text.Length,
                plan.TotalDuration,
                _transmissionAttempts,
                evaluatedAtUtc - _startedAtUtc,
                OperatorProfileConfigured: true,
                RadioReady: true,
                ReceivePipelineHealthy: true,
                StopRequested: _stopRequested));
        if (decision.Allowed)
        {
            _transmissionAttempts++;
            _assistant.ConfirmSent(suggestion);
        }

        return AddEvent(
            phaseBefore,
            suggestion.Kind,
            plan.Text.Length,
            plan.TotalDuration,
            decision);
    }

    private QsoRobotDryRunEvent AddEvent(
        QsoPhase phaseBefore,
        QsoSuggestionKind? suggestionKind,
        int messageCharacters,
        TimeSpan estimatedDuration,
        QsoRobotPolicyDecision decision)
    {
        QsoRobotDryRunEvent auditEvent = new(
            _audit.Count + 1,
            phaseBefore,
            _assistant.Phase,
            suggestionKind,
            messageCharacters,
            estimatedDuration,
            decision);
        _audit.Add(auditEvent);
        return auditEvent;
    }
}
