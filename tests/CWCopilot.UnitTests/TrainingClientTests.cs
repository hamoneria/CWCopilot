using System.Net;
using System.Net.Http.Json;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class TrainingClientTests
{
    [Fact]
    public async Task AllTrainingActionsUseConfiguredStationTransportAndCredentials()
    {
        using TrainingHandler handler = new();
        using HttpClient http = new(handler);
        AgentApiClient client = new(http, new Uri("http://synthetic-relay.invalid/"),
            "synthetic-test-credential", "synthetic-client");

        TrainingRoomStatus room = await client.GetTrainingRoomAsync();
        TrainingHardwareFaults faults = await client.GetTrainingFaultsAsync();
        await client.ConfigureTrainingConditionsAsync(new(Seed: 7));
        TrainingScenarioReceipt scenario = await client.StartTrainingScenarioAsync(new("clean", Seed: 7));
        await client.StopTrainingScenarioAsync();
        await client.StopTrainingTransmissionAsync("recording-replay");
        await client.StartTrainingTransmissionAsync(new("recording-replay", 14_060_000, [0, 0]));
        await client.ConfigureTrainingFaultsAsync(new(false, false, StuckTransmit: true));

        Assert.Equal("synthetic-room", room.Name);
        Assert.True(faults.StuckTransmit);
        Assert.Equal(7, scenario.Seed);
        Assert.Equal(8, handler.Requests.Count);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal("synthetic-relay.invalid", request.Uri.Host);
            Assert.Equal("synthetic-test-credential", request.Credential);
            Assert.Equal("synthetic-client", request.Instance);
        });
        Assert.Collection(handler.Requests,
            request => Assert.Equal(("GET", "/training/v1/room"), (request.Method, request.Uri.AbsolutePath)),
            request => Assert.Equal(("GET", "/training/v1/faults"), (request.Method, request.Uri.AbsolutePath)),
            request => Assert.Equal(("PUT", "/training/v1/conditions"), (request.Method, request.Uri.AbsolutePath)),
            request => Assert.Equal(("POST", "/training/v1/scenarios"), (request.Method, request.Uri.AbsolutePath)),
            request => Assert.Equal(("DELETE", "/training/v1/scenarios"), (request.Method, request.Uri.AbsolutePath)),
            request => Assert.Equal(("DELETE", "/training/v1/transmissions/recording-replay"), (request.Method, request.Uri.AbsolutePath)),
            request => Assert.Equal(("POST", "/training/v1/transmissions"), (request.Method, request.Uri.AbsolutePath)),
            request => Assert.Contains("\"stuckTransmit\":true", request.Body, StringComparison.Ordinal));
    }

    private sealed class TrainingHandler : HttpMessageHandler
    {
        public List<(string Method, Uri Uri, string Credential, string Instance, string Body)> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method.Method, request.RequestUri!,
                request.Headers.GetValues(AgentProtocol.AccessTokenHeaderName).Single(),
                request.Headers.GetValues(AgentProtocol.ClientInstanceHeaderName).Single(),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            HttpContent content = request.Method == HttpMethod.Get
                ? request.RequestUri!.AbsolutePath.EndsWith("/faults", StringComparison.Ordinal)
                    ? JsonContent.Create(new TrainingHardwareFaults(false, false, StuckTransmit: true))
                    : JsonContent.Create(new TrainingRoomStatus("synthetic-room", 8000, 0.002, 0))
                : request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/scenarios", StringComparison.Ordinal)
                    ? JsonContent.Create(new TrainingScenarioReceipt("clean", 7, 5, ["XX0TEST"]))
                    : JsonContent.Create(new { });
            return new(HttpStatusCode.OK) { Content = content };
        }
    }
}
