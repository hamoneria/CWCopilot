using CWCopilot.Agent;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class AgentIdleEventStreamTests
{
    [Fact]
    public async Task IdleObserverReceivesOnlyKeepAliveCommentsAndCanDisconnect()
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-idle-events-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var app = await AgentHostApplication.CreateAsync([], new CWCopilotDataPaths(root, root, true),
            new AgentOptions(new Uri("http://127.0.0.1:0")));
        try
        {
            await app.StartAsync();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(25));
            using HttpClient client = new();
            using HttpResponseMessage response = await client.GetAsync(
                new Uri(new Uri(app.Urls.Single()), "/api/v1/events"),
                HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            using StreamReader reader = new(await response.Content.ReadAsStreamAsync(timeout.Token));
            Assert.Equal(": connected", await reader.ReadLineAsync(timeout.Token));
            Assert.Equal(string.Empty, await reader.ReadLineAsync(timeout.Token));
            Assert.Equal(": keep-alive", await reader.ReadLineAsync(timeout.Token));
            Assert.Equal(string.Empty, await reader.ReadLineAsync(timeout.Token));
        }
        finally
        {
            using CancellationTokenSource shutdown = new(TimeSpan.FromSeconds(5));
            await app.StopAsync(shutdown.Token);
            await app.DisposeAsync();
            Directory.Delete(root, true);
        }
    }
}
