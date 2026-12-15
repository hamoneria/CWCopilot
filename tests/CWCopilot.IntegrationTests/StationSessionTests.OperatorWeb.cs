using System.Net;
using System.Net.Http.Json;
using CWCopilot.Contracts;

namespace CWCopilot.IntegrationTests;

public sealed partial class StationSessionTests
{
    [Fact]
    public async Task BrowserPanelAssetsArePublicButApiStillRequiresStationCredential()
    {
        await using Station station = await Station.StartAsync();
        using HttpClient browser = new() { BaseAddress = station.Origin };
        foreach (string asset in new[] { "operator/", "operator/app.js", "operator/protocol.mjs", "operator/style.css" })
        {
            using HttpResponseMessage response = await browser.GetAsync(asset);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
            string content = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(Station.Token, content, StringComparison.Ordinal);
            Assert.DoesNotContain(Station.MonitorToken, content, StringComparison.Ordinal);
        }
        using HttpResponseMessage denied = await browser.GetAsync("api/v1/session");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        browser.DefaultRequestHeaders.Add(AgentProtocol.AccessTokenHeaderName, Station.MonitorToken);
        using HttpResponseMessage observed = await browser.GetAsync("api/v1/session");
        Assert.Equal(HttpStatusCode.OK, observed.StatusCode);
        using HttpResponseMessage mutation = await browser.PostAsJsonAsync("api/v1/operator/lease", new AcquireOperatorLeaseRequest("synthetic browser"));
        Assert.Equal(HttpStatusCode.Forbidden, mutation.StatusCode);
    }

    [Fact]
    public async Task BrowserCommandsRejectCrossOriginEvenWithCorrectCredential()
    {
        await using Station station = await Station.StartAsync();
        using HttpClient browser = new() { BaseAddress = station.Origin };
        browser.DefaultRequestHeaders.Add(AgentProtocol.AccessTokenHeaderName, Station.Token);
        browser.DefaultRequestHeaders.Add("Origin", "https://unrelated.example.invalid");
        using HttpResponseMessage crossOrigin = await browser.PostAsJsonAsync("api/v1/control/stop", new { });
        Assert.Equal(HttpStatusCode.Forbidden, crossOrigin.StatusCode);
        browser.DefaultRequestHeaders.Remove("Origin");
        browser.DefaultRequestHeaders.Add("Origin", station.Origin.GetLeftPart(UriPartial.Authority));
        using HttpResponseMessage sameOrigin = await browser.PostAsJsonAsync("api/v1/control/stop", new { });
        Assert.Equal(HttpStatusCode.Accepted, sameOrigin.StatusCode);
        browser.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        using HttpResponseMessage crossSite = await browser.GetAsync("api/v1/session");
        Assert.Equal(HttpStatusCode.Forbidden, crossSite.StatusCode);
    }
}
