using System.Globalization;
using System.Text.RegularExpressions;
using CWCopilot.Contracts;

namespace CWCopilot.SimulatorHost;

public sealed partial class VirtualEtherState(TimeProvider timeProvider)
{
    public const string ProtocolVersion = "1.0";
    private static readonly TimeSpan StationTimeout = TimeSpan.FromSeconds(30);
    private const int MaximumRetainedDeliveriesPerStation = 512;
    private readonly object _sync = new();
    private readonly Dictionary<string, Station> _stations =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Transmission> _transmissions =
        new(StringComparer.Ordinal);
    private long _deliverySequence;

    public DateTimeOffset StartedAtUtc { get; } = timeProvider.GetUtcNow();

    public VirtualStationSnapshot Register(VirtualStationRegistration request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateStationId(request.StationId);
        ValidateTuning(request.FrequencyHz, request.Mode);
        lock (_sync)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            RemoveExpiredTransmissionsLocked(now);
            RemoveExpiredStationsLocked(now);
            if (!_stations.TryGetValue(request.StationId, out Station? station))
            {
                station = new Station(request.StationId);
                _stations.Add(station.Id, station);
            }
            else if (!string.IsNullOrWhiteSpace(request.InstanceId) &&
                     !string.Equals(
                         station.InstanceId,
                         request.InstanceId,
                         StringComparison.Ordinal))
            {
                AbortStationTransmissionsLocked(station.Id);
                station.Deliveries.Clear();
                station.ActiveTransmissionId = null;
            }

            station.InstanceId = request.InstanceId;
            station.FrequencyHz = request.FrequencyHz;
            station.Mode = request.Mode;
            station.IsReceiving = request.IsReceiving;
            station.LastSeenUtc = now;
            return station.Snapshot();
        }
    }

    public VirtualTransmissionStartResponse StartTransmission(
        VirtualTransmissionStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateStationId(request.StationId);
        ValidateTuning(request.FrequencyHz, request.Mode);
        string text = NormalizeText(request.Text);
        if (request.WordsPerMinute is < 3 or > 80 ||
            !double.IsFinite(request.PlannedDurationSeconds) ||
            request.PlannedDurationSeconds is <= 0 or > 120)
        {
            throw BadRequest(
                "invalid_transmission_timing",
                "Virtual transmission timing is outside supported bounds.");
        }

        lock (_sync)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            RemoveExpiredTransmissionsLocked(now);
            RemoveExpiredStationsLocked(now);
            if (!_stations.TryGetValue(request.StationId, out Station? sender))
            {
                throw Conflict(
                    "station_not_registered",
                    "Virtual Agent must register before transmitting.");
            }
            if (sender.ActiveTransmissionId is not null)
            {
                throw Conflict(
                    "station_already_transmitting",
                    "Virtual Agent already has an active transmission.");
            }

            string id = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            HashSet<string> recipients = _stations.Values
                .Where(station =>
                    !station.Id.Equals(request.StationId, StringComparison.OrdinalIgnoreCase) &&
                    station.IsReceiving &&
                    station.ActiveTransmissionId is null &&
                    SameChannel(
                        request.FrequencyHz,
                        request.Mode,
                        station.FrequencyHz,
                        station.Mode))
                .Select(static station => station.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Transmission transmission = new(
                id,
                request.StationId,
                text,
                request.WordsPerMinute,
                request.FrequencyHz,
                request.Mode,
                now,
                now.AddSeconds(request.PlannedDurationSeconds + 5),
                request.PlannedDurationSeconds,
                recipients);
            foreach (Transmission active in _transmissions.Values.Where(active =>
                         SameChannel(
                             request.FrequencyHz,
                             request.Mode,
                             active.FrequencyHz,
                             active.Mode)))
            {
                active.CollidingStationIds.Add(request.StationId);
                transmission.CollidingStationIds.Add(active.StationId);
            }

            _transmissions.Add(id, transmission);
            sender.ActiveTransmissionId = id;
            sender.IsReceiving = false;
            sender.LastSeenUtc = now;
            return new VirtualTransmissionStartResponse(id, now);
        }
    }

    public void FinishTransmission(
        string transmissionId,
        VirtualTransmissionFinishRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_sync)
        {
            if (!_transmissions.Remove(transmissionId, out Transmission? transmission))
            {
                return;
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            if (_stations.TryGetValue(transmission.StationId, out Station? sender) &&
                sender.ActiveTransmissionId == transmissionId)
            {
                sender.ActiveTransmissionId = null;
                sender.IsReceiving = true;
                sender.LastSeenUtc = now;
            }
            if (!request.Completed)
            {
                return;
            }

            IReadOnlyList<string> participants =
                new[] { transmission.StationId }
                    .Concat(transmission.CollidingStationIds)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            VirtualEtherDeliveryKind kind = transmission.CollidingStationIds.Count == 0
                ? VirtualEtherDeliveryKind.Decoded
                : VirtualEtherDeliveryKind.Collision;
            foreach (string recipientId in transmission.RecipientStationIds)
            {
                if (!_stations.TryGetValue(recipientId, out Station? recipient) ||
                    !recipient.IsReceiving ||
                    recipient.ActiveTransmissionId is not null ||
                    !SameChannel(
                        transmission.FrequencyHz,
                        transmission.Mode,
                        recipient.FrequencyHz,
                        recipient.Mode))
                {
                    continue;
                }

                recipient.Deliveries.Add(new VirtualEtherDelivery(
                    ++_deliverySequence,
                    kind,
                    kind == VirtualEtherDeliveryKind.Decoded
                        ? transmission.Text
                        : null,
                    transmission.WordsPerMinute,
                    transmission.FrequencyHz,
                    transmission.Mode,
                    transmission.StartedAtUtc,
                    now,
                    participants,
                    transmission.Id));
                if (recipient.Deliveries.Count > MaximumRetainedDeliveriesPerStation)
                {
                    recipient.Deliveries.RemoveRange(
                        0,
                        recipient.Deliveries.Count - MaximumRetainedDeliveriesPerStation);
                }
            }
        }
    }

    public void StopStation(string stationId)
    {
        ValidateStationId(stationId);
        string[] active;
        lock (_sync)
        {
            active = _transmissions.Values
                .Where(transmission =>
                    transmission.StationId.Equals(
                        stationId,
                        StringComparison.OrdinalIgnoreCase))
                .Select(static transmission => transmission.Id)
                .ToArray();
        }
        foreach (string transmissionId in active)
        {
            FinishTransmission(
                transmissionId,
                new VirtualTransmissionFinishRequest(Completed: false));
        }
        lock (_sync)
        {
            if (_stations.TryGetValue(stationId, out Station? station))
            {
                station.IsReceiving = false;
                station.ActiveTransmissionId = null;
                station.LastSeenUtc = timeProvider.GetUtcNow();
            }
        }
    }

    public VirtualEtherDeliveriesResponse GetDeliveries(
        string stationId,
        long afterSequence)
    {
        ValidateStationId(stationId);
        if (afterSequence < 0)
        {
            throw BadRequest(
                "invalid_sequence",
                "Delivery sequence must be zero or greater.");
        }

        lock (_sync)
        {
            RemoveExpiredTransmissionsLocked(timeProvider.GetUtcNow());
            if (!_stations.TryGetValue(stationId, out Station? station))
            {
                throw Conflict(
                    "station_not_registered",
                    "Virtual Agent must register before receiving.");
            }

            VirtualEtherDelivery[] deliveries = station.Deliveries
                .Where(delivery => delivery.Sequence > afterSequence)
                .OrderBy(static delivery => delivery.Sequence)
                .ToArray();
            VirtualOnAirSignal[] onAirSignals = station.IsReceiving &&
                station.ActiveTransmissionId is null
                    ? _transmissions.Values
                        .Where(transmission =>
                            transmission.RecipientStationIds.Contains(station.Id) &&
                            SameChannel(
                                transmission.FrequencyHz,
                                transmission.Mode,
                                station.FrequencyHz,
                                station.Mode))
                        .OrderBy(static transmission => transmission.StartedAtUtc)
                        .Select(transmission =>
                            transmission.OnAirSnapshot(timeProvider.GetUtcNow()))
                        .ToArray()
                    : [];
            return new VirtualEtherDeliveriesResponse(
                deliveries.LastOrDefault()?.Sequence ?? afterSequence,
                deliveries,
                onAirSignals);
        }
    }

    public VirtualEtherStatusResponse GetStatus()
    {
        lock (_sync)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            RemoveExpiredTransmissionsLocked(now);
            RemoveExpiredStationsLocked(now);
            return new VirtualEtherStatusResponse(
                ProtocolVersion,
                StartedAtUtc,
                now,
                _stations.Values
                    .OrderBy(static station => station.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(static station => station.Snapshot())
                    .ToArray(),
                _transmissions.Values
                    .OrderBy(static transmission => transmission.StartedAtUtc)
                    .Select(static transmission => transmission.Snapshot())
                    .ToArray());
        }
    }

    private void RemoveExpiredStationsLocked(DateTimeOffset now)
    {
        string[] expired = _stations.Values
            .Where(station =>
                station.ActiveTransmissionId is null &&
                now - station.LastSeenUtc > StationTimeout)
            .Select(static station => station.Id)
            .ToArray();
        foreach (string id in expired)
        {
            _stations.Remove(id);
        }
    }

    private void RemoveExpiredTransmissionsLocked(DateTimeOffset now)
    {
        string[] expired = _transmissions.Values
            .Where(transmission => now > transmission.ExpiresAtUtc)
            .Select(static transmission => transmission.Id)
            .ToArray();
        foreach (string id in expired)
        {
            if (!_transmissions.Remove(id, out Transmission? transmission))
            {
                continue;
            }
            if (_stations.TryGetValue(transmission.StationId, out Station? sender) &&
                sender.ActiveTransmissionId == id)
            {
                sender.ActiveTransmissionId = null;
            }
        }
    }

    private void AbortStationTransmissionsLocked(string stationId)
    {
        string[] transmissionIds = _transmissions.Values
            .Where(transmission =>
                transmission.StationId.Equals(
                    stationId,
                    StringComparison.OrdinalIgnoreCase))
            .Select(static transmission => transmission.Id)
            .ToArray();
        foreach (string transmissionId in transmissionIds)
        {
            _transmissions.Remove(transmissionId);
        }
    }

    private static bool SameChannel(
        long leftFrequencyHz,
        AgentRadioMode leftMode,
        long rightFrequencyHz,
        AgentRadioMode rightMode) =>
        leftFrequencyHz == rightFrequencyHz && leftMode == rightMode;

    private static void ValidateTuning(long frequencyHz, AgentRadioMode mode)
    {
        if (frequencyHz is < 100_000 or > 3_000_000_000)
        {
            throw BadRequest(
                "invalid_frequency",
                "Virtual frequency must be between 100 kHz and 3 GHz.");
        }
        if (!Enum.IsDefined(mode))
        {
            throw BadRequest("invalid_mode", "Virtual radio mode is invalid.");
        }
    }

    private static string NormalizeText(string value)
    {
        string normalized = value?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalized.Length is < 1 or > 600)
        {
            throw BadRequest(
                "invalid_cw_text",
                "Virtual CW text must contain between 1 and 600 characters.");
        }
        return normalized;
    }

    private static void ValidateStationId(string value)
    {
        if (!StationIdRegex().IsMatch(value ?? string.Empty))
        {
            throw BadRequest(
                "invalid_station_id",
                "Station ID must contain 1-64 ASCII letters, digits, '.', '-' or '_'.");
        }
    }

    private static SimulatorApiException BadRequest(string code, string message) =>
        new(StatusCodes.Status400BadRequest, code, message);

    private static SimulatorApiException Conflict(string code, string message) =>
        new(StatusCodes.Status409Conflict, code, message);

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex StationIdRegex();

    private sealed class Station(string id)
    {
        public string Id { get; } = id;
        public long FrequencyHz { get; set; }
        public AgentRadioMode Mode { get; set; } = AgentRadioMode.Cw;
        public bool IsReceiving { get; set; }
        public DateTimeOffset LastSeenUtc { get; set; }
        public string? ActiveTransmissionId { get; set; }
        public string? InstanceId { get; set; }
        public List<VirtualEtherDelivery> Deliveries { get; } = [];

        public VirtualStationSnapshot Snapshot() =>
            new(Id, FrequencyHz, Mode, IsReceiving, LastSeenUtc);
    }

    private sealed class Transmission(
        string id,
        string stationId,
        string text,
        double wordsPerMinute,
        long frequencyHz,
        AgentRadioMode mode,
        DateTimeOffset startedAtUtc,
        DateTimeOffset expiresAtUtc,
        double plannedDurationSeconds,
        HashSet<string> recipientStationIds)
    {
        public string Id { get; } = id;
        public string StationId { get; } = stationId;
        public string Text { get; } = text;
        public double WordsPerMinute { get; } = wordsPerMinute;
        public long FrequencyHz { get; } = frequencyHz;
        public AgentRadioMode Mode { get; } = mode;
        public DateTimeOffset StartedAtUtc { get; } = startedAtUtc;
        public DateTimeOffset ExpiresAtUtc { get; } = expiresAtUtc;
        public double PlannedDurationSeconds { get; } = plannedDurationSeconds;
        public HashSet<string> RecipientStationIds { get; } = recipientStationIds;
        public HashSet<string> CollidingStationIds { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public VirtualTransmissionSnapshot Snapshot() =>
            new(
                Id,
                StationId,
                FrequencyHz,
                Mode,
                StartedAtUtc,
                CollidingStationIds.Count > 0);

        public VirtualOnAirSignal OnAirSnapshot(DateTimeOffset now) =>
            new(
                Id,
                StationId,
                Text,
                WordsPerMinute,
                FrequencyHz,
                Mode,
                StartedAtUtc,
                PlannedDurationSeconds,
                CollidingStationIds.Count > 0,
                Math.Clamp(
                    (now - StartedAtUtc).TotalSeconds,
                    0,
                    PlannedDurationSeconds));
    }
}
