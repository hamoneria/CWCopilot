using CWCopilot.AI;

namespace CWCopilot.UnitTests;

public sealed class AiEndpointPolicyTests
{
    [Theory]
    [InlineData("http://127.0.0.1:11434/v1")]
    [InlineData("http://localhost:1234/v1/")]
    [InlineData("http://[::1]:8080/v1")]
    [InlineData("https://models.example.test/v1")]
    public void AllowsHttpsOrLoopbackHttpForCustomProvider(string endpoint)
    {
        Uri resolved = AiEndpointPolicy.Resolve(
            AiProviderCatalog.GetRequired("openai-compatible"),
            endpoint);

        Assert.Equal(endpoint.TrimEnd('/') + '/', resolved.AbsoluteUri);
    }

    [Theory]
    [InlineData("http://192.0.2.1/v1")]
    [InlineData("ftp://localhost/v1")]
    [InlineData("https://user:pass@example.test/v1")]
    [InlineData("https://example.test/v1?key=secret")]
    public void RejectsUnsafeCustomEndpoint(string endpoint)
    {
        AiProviderException exception = Assert.Throws<AiProviderException>(() =>
            AiEndpointPolicy.Resolve(
                AiProviderCatalog.GetRequired("openai-compatible"),
                endpoint));

        Assert.Equal("endpoint_unsafe", exception.Code);
        Assert.DoesNotContain("secret", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsReplacementEndpointForCloudProvider()
    {
        AiProviderException exception = Assert.Throws<AiProviderException>(() =>
            AiEndpointPolicy.Resolve(
                AiProviderCatalog.GetRequired("openai"),
                "https://proxy.example.test/v1"));

        Assert.Equal("endpoint_fixed", exception.Code);
    }
}
