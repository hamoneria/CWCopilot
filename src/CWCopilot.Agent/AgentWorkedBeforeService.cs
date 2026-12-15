using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Storage.Adif;

namespace CWCopilot.Agent;

public sealed class AgentWorkedBeforeService(
    AgentStationProfileStore stationStore,
    AgentStationLogbookStore logbookStore,
    TimeProvider timeProvider) : IDisposable
{
    private const int MaximumWindowHours = 8_760;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Reservation> _reservations = new(StringComparer.Ordinal);

    public async Task<WorkedBeforeResponse> CheckAsync(
        CheckWorkedBeforeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            PurgeExpired(now);
            ActiveAgentStationProfile station = await stationStore
                .GetActiveAsync(cancellationToken)
                .ConfigureAwait(false);
            IReadOnlyList<AdifLogRecord> records = await logbookStore
                .ReadAsync(cancellationToken)
                .ConfigureAwait(false);
            string callsign = NormalizeCallsign(request.Callsign);
            string band = ResolveBand(request.FrequencyHz);
            WorkedReservationAction action = request.EffectiveReservationAction;
            DateTimeOffset cutoff = now.AddHours(-request.WindowHours);
            AdifLogRecord? sameBand = records
                .Where(record =>
                    request.WindowHours > 0 &&
                    record.StartedAtUtc >= cutoff &&
                    NormalizeCallsign(record.Callsign) == callsign &&
                    record.FrequencyMegahertz is decimal frequency &&
                    ResolveBand(frequency) == band)
                .OrderByDescending(static record => record.StartedAtUtc)
                .FirstOrDefault();
            AdifLogRecord? otherBand = records
                .Where(record =>
                    request.WindowHours > 0 &&
                    record.StartedAtUtc >= cutoff &&
                    NormalizeCallsign(record.Callsign) == callsign &&
                    record.FrequencyMegahertz is decimal frequency &&
                    ResolveBand(frequency) != band)
                .OrderByDescending(static record => record.StartedAtUtc)
                .FirstOrDefault();

            string reservationKey = $"{station.Id}|{callsign}|{band}";
            if (action is WorkedReservationAction.Release or WorkedReservationAction.Commit &&
                _reservations.TryGetValue(reservationKey, out Reservation? owned) &&
                string.Equals(owned.SessionId, request.SessionId, StringComparison.Ordinal))
            {
                _reservations.Remove(reservationKey);
            }
            bool hasReservation = _reservations.TryGetValue(
                reservationKey,
                out Reservation? reservation);
            bool reservedByOther = reservation is not null &&
                !string.Equals(
                    reservation.SessionId,
                    request.SessionId,
                    StringComparison.Ordinal);
            WorkedBeforeDecision decision = reservedByOther
                ? WorkedBeforeDecision.ReservedByAnotherSession
                : action == WorkedReservationAction.Renew &&
                    (!hasReservation ||
                     !string.Equals(
                         reservation!.SessionId,
                         request.SessionId,
                         StringComparison.Ordinal))
                    ? WorkedBeforeDecision.ReservationNotOwned
                : sameBand is not null
                ? WorkedBeforeDecision.WorkedThisBandWithinWindow
                : otherBand is not null
                    ? WorkedBeforeDecision.WorkedOtherBandWithinWindow
                    : WorkedBeforeDecision.NeverWorked;
            bool allowed = decision == WorkedBeforeDecision.NeverWorked ||
                decision == WorkedBeforeDecision.WorkedOtherBandWithinWindow && request.Scope == RepeatQsoScope.SameBand;
            bool reserved = false;
            DateTimeOffset? reservationExpiresAtUtc = null;
            if ((action == WorkedReservationAction.Acquire ||
                 action == WorkedReservationAction.Renew &&
                 hasReservation &&
                 string.Equals(
                     reservation!.SessionId,
                     request.SessionId,
                     StringComparison.Ordinal)) &&
                allowed)
            {
                reservationExpiresAtUtc = now.AddSeconds(request.ReservationSeconds);
                _reservations[reservationKey] = new Reservation(
                    request.SessionId!,
                    reservationExpiresAtUtc.Value);
                reserved = true;
            }

            return new WorkedBeforeResponse(
                decision,
                callsign,
                band,
                allowed,
                sameBand?.StartedAtUtc,
                otherBand?.FrequencyMegahertz is decimal otherFrequency
                    ? ResolveBand(otherFrequency)
                    : null,
                reserved,
                reservationExpiresAtUtc);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ReleaseAllAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _reservations.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void PurgeExpired(DateTimeOffset now)
    {
        foreach (string key in _reservations
                     .Where(pair => pair.Value.ExpiresAtUtc <= now)
                     .Select(static pair => pair.Key)
                     .ToArray())
        {
            _reservations.Remove(key);
        }
    }

    private static void Validate(CheckWorkedBeforeRequest request)
    {
        _ = new RadioFrequency(request.FrequencyHz);
        _ = NormalizeCallsign(request.Callsign);
        WorkedReservationAction action = request.EffectiveReservationAction;
        if (!Enum.IsDefined(request.Scope) || request.WindowHours is < 0 or > MaximumWindowHours ||
            (action is WorkedReservationAction.Acquire or WorkedReservationAction.Renew) &&
                (request.ReservationSeconds is < 30 or > 300) ||
            action != WorkedReservationAction.Inspect &&
                string.IsNullOrWhiteSpace(request.SessionId))
        {
            throw new ArgumentOutOfRangeException(nameof(request));
        }
    }

    private static string NormalizeCallsign(string value)
        => CallsignIdentity.NormalizeBase(value);

    private static string ResolveBand(long frequencyHz) =>
        IaruRegion1CwBandCatalog.Find(new RadioFrequency(frequencyHz))?.Name ??
        $"frequency:{frequencyHz}";

    private static string ResolveBand(decimal frequencyMegahertz)
    {
        long frequencyHz = checked((long)Math.Round(
            frequencyMegahertz * 1_000_000m,
            MidpointRounding.AwayFromZero));
        return ResolveBand(frequencyHz);
    }

    private sealed record Reservation(string SessionId, DateTimeOffset ExpiresAtUtc);

    public void Dispose()
    {
        _gate.Dispose();
        GC.SuppressFinalize(this);
    }
}
