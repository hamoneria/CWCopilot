using System.Net;
using System.Text;
using CWCopilot.AI;

namespace CWCopilot.UnitTests;

public sealed class SafeAiHttpTransportTests
{
    [Fact]
    public async Task DoesNotExposeProviderErrorBody()
    {
        const string privateBody = "synthetic-private-provider-body";
        using SafeAiHttpTransport transport = new(
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(privateBody)
            }));
        using HttpRequestMessage request = new(
            HttpMethod.Get,
            "https://api.example.test/v1/models");

        AiProviderException exception = await Assert.ThrowsAsync<AiProviderException>(() =>
            transport.SendJsonAsync(request));

        Assert.Equal("provider_rejected_request", exception.Code);
        Assert.Equal(400, exception.StatusCode);
        Assert.DoesNotContain(privateBody, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(privateBody, exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BlocksRedirectWithoutFollowingIt()
    {
        int calls = 0;
        using SafeAiHttpTransport transport = new(
            new StubHandler(_ =>
            {
                calls++;
                return new HttpResponseMessage(HttpStatusCode.Redirect)
                {
                    Headers = { Location = new Uri("https://other.example.test/") }
                };
            }));
        using HttpRequestMessage request = new(
            HttpMethod.Get,
            "https://api.example.test/v1/models");

        AiProviderException exception = await Assert.ThrowsAsync<AiProviderException>(() =>
            transport.SendJsonAsync(request));

        Assert.Equal("redirect_blocked", exception.Code);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task EnforcesResponseLimitWhenContentLengthIsUnknown()
    {
        using SafeAiHttpTransport transport = new(
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(
                    new MemoryStream(Encoding.UTF8.GetBytes(new string('X', 65))))
            }),
            new SafeAiHttpTransportOptions { MaximumResponseBytes = 64 });
        using HttpRequestMessage request = new(
            HttpMethod.Get,
            "https://api.example.test/v1/models");

        AiProviderException exception = await Assert.ThrowsAsync<AiProviderException>(() =>
            transport.SendJsonAsync(request));

        Assert.Equal("response_too_large", exception.Code);
    }

    private sealed class StubHandler(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
