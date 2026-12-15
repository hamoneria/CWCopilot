using CWCopilot.Contracts;

namespace CWCopilot.Web;

public sealed record WebStationIdentity(
    string ProfileId,
    string ProfileName,
    string Callsign,
    string RadioModel,
    string AgentEndpoint)
{
    public static WebStationIdentity Create(
        AgentSettingsResponse settings,
        Uri agentUri)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(agentUri);

        return new WebStationIdentity(
            settings.StationProfileId,
            settings.StationProfileName,
            settings.Operator?.Callsign ?? "—",
            settings.Hardware.RadioModel ?? "—",
            agentUri.Authority);
    }
}
