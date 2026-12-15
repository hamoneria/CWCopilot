namespace CWCopilot.Contracts;

public enum WorkedBeforeDecision
{
    NeverWorked,
    WorkedThisBandWithinWindow,
    WorkedOtherBandWithinWindow,
    ReservedByAnotherSession,
    ReservationNotOwned
}

public enum WorkedReservationAction
{
    Inspect,
    Acquire,
    Renew,
    Release,
    Commit
}

public sealed record CheckWorkedBeforeRequest(
    string Callsign,
    long FrequencyHz,
    int WindowHours = 24,
    string? SessionId = null,
    bool Reserve = false,
    int ReservationSeconds = 60,
    WorkedReservationAction ReservationAction = WorkedReservationAction.Inspect,
    RepeatQsoScope Scope = RepeatQsoScope.SameBand)
{
    public WorkedReservationAction EffectiveReservationAction =>
        ReservationAction == WorkedReservationAction.Inspect && Reserve
            ? WorkedReservationAction.Acquire
            : ReservationAction;
}

public sealed record WorkedBeforeResponse(
    WorkedBeforeDecision Decision,
    string NormalizedCallsign,
    string BandName,
    bool AutomaticReplyAllowed,
    DateTimeOffset? LastWorkedAtUtc = null,
    string? OtherBandName = null,
    bool Reserved = false,
    DateTimeOffset? ReservationExpiresAtUtc = null);
