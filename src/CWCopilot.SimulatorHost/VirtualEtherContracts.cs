using CWCopilot.Contracts;

namespace CWCopilot.SimulatorHost;

public enum VirtualEtherDeliveryKind
{
    Decoded,
    Collision
}

public sealed record VirtualStationRegistration(
    string StationId,
    long FrequencyHz,
    AgentRadioMode Mode,
    bool IsReceiving,
    string? InstanceId = null);

public sealed record VirtualStationSnapshot(
    string StationId,
    long FrequencyHz,
    AgentRadioMode Mode,
    bool IsReceiving,
    DateTimeOffset LastSeenUtc);

public sealed record VirtualTransmissionStartRequest(
    string StationId,
    string Text,
    double WordsPerMinute,
    long FrequencyHz,
    AgentRadioMode Mode,
    double PlannedDurationSeconds);

public sealed record VirtualTransmissionStartResponse(
    string TransmissionId,
    DateTimeOffset StartedAtUtc);

public sealed record VirtualTransmissionFinishRequest(bool Completed);

public sealed record VirtualTransmissionSnapshot(
    string TransmissionId,
    string StationId,
    long FrequencyHz,
    AgentRadioMode Mode,
    DateTimeOffset StartedAtUtc,
    bool HasCollision);

public sealed record VirtualOnAirSignal(
    string TransmissionId,
    string StationId,
    string Text,
    double WordsPerMinute,
    long FrequencyHz,
    AgentRadioMode Mode,
    DateTimeOffset StartedAtUtc,
    double PlannedDurationSeconds,
    bool HasCollision,
    double ElapsedSeconds = 0);

public sealed record VirtualEtherDelivery(
    long Sequence,
    VirtualEtherDeliveryKind Kind,
    string? Text,
    double WordsPerMinute,
    long FrequencyHz,
    AgentRadioMode Mode,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc,
    IReadOnlyList<string> TransmittingStationIds,
    string? TransmissionId = null);

public sealed record VirtualEtherDeliveriesResponse(
    long LatestSequence,
    IReadOnlyList<VirtualEtherDelivery> Deliveries,
    IReadOnlyList<VirtualOnAirSignal>? OnAirSignals = null);

public sealed record VirtualEtherStatusResponse(
    string ProtocolVersion,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset TimestampUtc,
    IReadOnlyList<VirtualStationSnapshot> Stations,
    IReadOnlyList<VirtualTransmissionSnapshot> ActiveTransmissions);

public sealed record VirtualAgentTransmissionEvent(
    Guid LocalTransmissionId,
    bool Started,
    bool Completed,
    string Text,
    double WordsPerMinute,
    long FrequencyHz,
    AgentRadioMode Mode,
    TimeSpan PlannedDuration);
