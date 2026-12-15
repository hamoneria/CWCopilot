namespace CWCopilot.Agent.Training;

public sealed record TrainingStationOptions(string StationId, Uri RoomUri, string? RoomToken = null, bool HostsRoom = false);
