using CWCopilot.Domain.Qso;

namespace CWCopilot.Application.Qso;

public sealed record QsoRobotDryRunEvent(
    int Sequence,
    QsoPhase PhaseBefore,
    QsoPhase PhaseAfter,
    QsoSuggestionKind? SuggestionKind,
    int MessageCharacters,
    TimeSpan EstimatedDuration,
    QsoRobotPolicyDecision Decision);
