using CWCopilot.Contracts;
using CWCopilot.Web;

namespace CWCopilot.UnitTests;

public sealed class WebStationIdentityTests
{
    [Fact]
    public void IdentityComesFromTheSelectedAgentInsteadOfSimulatorUi()
    {
        AgentSettingsResponse settings = new(
            new AgentOperatorProfile("XX0TEST", null, null, null, null, null),
            new AgentHardwareSettings(
                "Synthetic station C",
                null,
                19_200,
                "Synthetic audio",
                true),
            StationProfileId: "station-c",
            StationProfileName: "Station C",
            RadioModelId: "virtual-radio");

        WebStationIdentity identity = WebStationIdentity.Create(
            settings,
            new Uri("http://192.0.2.30:7340"));

        Assert.Equal("station-c", identity.ProfileId);
        Assert.Equal("Station C", identity.ProfileName);
        Assert.Equal("XX0TEST", identity.Callsign);
        Assert.Equal("Synthetic station C", identity.RadioModel);
        Assert.Equal("192.0.2.30:7340", identity.AgentEndpoint);
    }

    [Fact]
    public void MissingOptionalAgentIdentityUsesVisibleNeutralValues()
    {
        AgentSettingsResponse settings = new(
            null,
            new AgentHardwareSettings(
                null,
                null,
                19_200,
                null,
                false));

        WebStationIdentity identity = WebStationIdentity.Create(
            settings,
            new Uri("http://127.0.0.1:7310"));

        Assert.Equal("—", identity.Callsign);
        Assert.Equal("—", identity.RadioModel);
    }
}
