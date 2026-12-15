using CWCopilot.SimulatorHost;
using CWCopilot.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace CWCopilot.IntegrationTests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DefaultPortCoexistenceTestGroup
{
    public const string Name = "Default port coexistence";
}

[Collection(DefaultPortCoexistenceTestGroup.Name)]
public sealed class DefaultPortCoexistenceTests
{
    [Fact]
    public async Task HardwareWebAndLocalSimulatorDefaultsListenTogether()
    {
        Uri webUri = new(WebClientOptions.DefaultListenUrl);
        SimulatorHostOptions simulatorOptions = SimulatorHostOptions.Parse(["--loopback"]);
        Assert.Equal(7320, webUri.Port);
        Assert.Equal(7330, simulatorOptions.ListenUri.Port);
        Assert.NotEqual(webUri.Port, simulatorOptions.ListenUri.Port);

        WebApplicationBuilder webBuilder = WebApplication.CreateSlimBuilder();
        webBuilder.WebHost.UseUrls(webUri.AbsoluteUri);
        await using WebApplication hardwareWeb = webBuilder.Build();
        hardwareWeb.MapGet("/acceptance/health", () => "WEB");

        await using WebApplication simulator = SimulatorHostApplication.Create(
            [],
            simulatorOptions);
        try
        {
            await hardwareWeb.StartAsync();
            await simulator.StartAsync();

            using HttpClient http = new();
            Assert.Equal(
                "WEB",
                await http.GetStringAsync(
                    new Uri(webUri, "/acceptance/health")));
            string simulationHealth = await http.GetStringAsync(
                new Uri(simulatorOptions.ListenUri, "/api/v1/health"));
            Assert.Contains("SIMULATION", simulationHealth, StringComparison.Ordinal);
        }
        finally
        {
            await simulator.StopAsync();
            await hardwareWeb.StopAsync();
        }
    }
}
