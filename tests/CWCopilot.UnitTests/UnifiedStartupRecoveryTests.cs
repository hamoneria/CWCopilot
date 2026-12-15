using System.Net;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace CWCopilot.UnitTests;

public sealed class UnifiedStartupRecoveryTests
{
    [Fact]
    public async Task FirstUnavailableHealthRetriesTheSameUnifiedServerWithoutLookingForSeparateAgent()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        int requests = 0;
        app.MapGet("/api/v1/health", () => ++requests == 1
            ? Results.StatusCode((int)HttpStatusCode.ServiceUnavailable)
            : Results.Json(new AgentHealthResponse("1.0", "1.0.0", "Healthy", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)));
        await app.StartAsync();
        try
        {
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await DesktopStartupCoordinator.EnsureAgentReadyAsync(new(new Uri(app.Urls.Single()), null, false),
                cancellationToken: deadline.Token, unifiedProduct: true);
            Assert.Equal(2, requests);
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task CancellingUnifiedStartupDoesNotStartLegacyHardwareAgent()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.MapGet("/api/v1/health", () => Results.StatusCode((int)HttpStatusCode.ServiceUnavailable));
        await app.StartAsync();
        try
        {
            using CancellationTokenSource deadline = new(TimeSpan.FromMilliseconds(150));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DesktopStartupCoordinator.EnsureAgentReadyAsync(
                new(new Uri(app.Urls.Single()), null, false), cancellationToken: deadline.Token, unifiedProduct: true));
        }
        finally { await app.StopAsync(); }
    }
}
