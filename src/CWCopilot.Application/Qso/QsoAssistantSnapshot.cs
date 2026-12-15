using System.Text.Json.Serialization;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;

namespace CWCopilot.Application.Qso;

/// <summary>Приватное состояние формального QSO. Восстановление состояния не разрешает и не запускает TX.</summary>
public sealed record QsoAssistantSnapshot(
    [property: JsonRequired] int Version,
    [property: JsonRequired] OperatorProfile Operator,
    [property: JsonRequired] QsoPhase Phase,
    [property: JsonRequired] string? RemoteCallsign,
    [property: JsonRequired] string? ReceivedRst,
    [property: JsonRequired] string? SentRst,
    [property: JsonRequired] QsoSuggestion? PendingSuggestion,
    [property: JsonRequired] bool OutgoingCq,
    [property: JsonRequired] QsoAssistantPolicy Policy)
{
    public const int CurrentVersion = 1;
}

public sealed record QsoAssistantPolicy(
    [property: JsonRequired] string DefaultRst,
    [property: JsonRequired] bool AllowDirectedStart,
    [property: JsonRequired] bool RequireTurnEnd);
