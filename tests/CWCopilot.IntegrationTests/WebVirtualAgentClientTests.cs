using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.SimulatorHost;
using CWCopilot.VirtualAgent;
using CWCopilot.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CWCopilot.IntegrationTests;

[Collection(DefaultPortCoexistenceTestGroup.Name)]
public sealed class WebVirtualAgentClientTests
{
    [Fact]
    public async Task WebSessionControlsSeparateVirtualAgentCThroughOrdinaryAgentApi()
    {
        await using WebApplication ether = SimulatorHostApplication.CreateEther(
            [],
            new SimulatorHostOptions(
                new Uri("http://127.0.0.1:0"),
                AllowLan: false));
        await ether.StartAsync();
        Uri etherUri = BoundAddress(ether);

        await using WebApplication stationC = VirtualAgentHostApplication.Create(
            [],
            new VirtualAgentOptions(
                new Uri("http://127.0.0.1:0"),
                etherUri,
                "station-c"));
        await stationC.StartAsync();
        Uri stationUri = BoundAddress(stationC);

        using HttpClient commandClient = new()
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        using HttpClient eventClient = new()
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        AgentApiClient ordinaryAgentClient = new(
            commandClient,
            stationUri,
            clientInstance: "web-station-c-smoke",
            eventHttpClient: eventClient);
        using WebOperatorSession webSession = new(
            ordinaryAgentClient,
            NullLogger<WebOperatorSession>.Instance);

        try
        {
            AgentHealthResponse health =
                await ordinaryAgentClient.GetHealthAsync();
            AgentSettingsResponse settings =
                await ordinaryAgentClient.GetSettingsAsync();
            WebStationIdentity identity =
                WebStationIdentity.Create(settings, stationUri);
            WebControlStatus control =
                await webSession.AcquireAsync(CancellationToken.None);
            AgentStatusResponse receiving = await webSession.StartReceiveAsync(
                new WebReceiveRequest(
                    14_050_000,
                    AgentRadioMode.Cw,
                    SquelchLevel: 0),
                CancellationToken.None);

            Assert.Equal(AgentProtocol.Version, health.ProtocolVersion);
            Assert.True(control.HasControl);
            Assert.Equal(stationUri.Authority, identity.AgentEndpoint);
            Assert.Equal(
                AgentDeviceConnectionState.Connected,
                receiving.Radio.ConnectionState);
            Assert.Equal(14_050_000, receiving.Radio.FrequencyHz);
            Assert.Equal("Cw", receiving.Radio.Mode);
            Assert.True(receiving.Audio.IsMonitoring);
        }
        finally
        {
            if (webSession.GetStatus().HasControl)
            {
                await webSession.StopReceiveAsync(CancellationToken.None);
                await webSession.ReleaseAsync(CancellationToken.None);
            }

            await stationC.StopAsync();
            await ether.StopAsync();
        }
    }

    private static Uri BoundAddress(WebApplication application)
    {
        IServer server = application.Services.GetRequiredService<IServer>();
        IServerAddressesFeature? addresses =
            server.Features.Get<IServerAddressesFeature>();
        return new Uri(Assert.Single(addresses?.Addresses ?? []));
    }
}
