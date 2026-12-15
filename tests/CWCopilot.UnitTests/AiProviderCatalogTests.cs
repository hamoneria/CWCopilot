using CWCopilot.AI;
using CWCopilot.Storage.Credentials;

namespace CWCopilot.UnitTests;

public sealed class AiProviderCatalogTests
{
    [Theory]
    [InlineData("openai", true, false)]
    [InlineData("anthropic", true, false)]
    [InlineData("deepseek", true, false)]
    [InlineData("yandex", true, false)]
    [InlineData("gigachat", true, false)]
    [InlineData("ollama", false, true)]
    [InlineData("lmstudio", false, true)]
    [InlineData("llamacpp", false, true)]
    public void DescribesCredentialAndLocalCapabilities(
        string providerId,
        bool requiresCredential,
        bool isLocal)
    {
        AiProviderDescriptor provider = AiProviderCatalog.GetRequired(providerId);

        Assert.Equal(requiresCredential, provider.RequiresCredential);
        Assert.Equal(isLocal, provider.IsLocal);
    }

    [Fact]
    public void UsesDifferentProtocolsWhereProviderRequiresIt()
    {
        Assert.Equal(
            AiProviderProtocol.AnthropicMessages,
            AiProviderCatalog.GetRequired("anthropic").Protocol);
        Assert.Equal(
            AiProviderProtocol.YandexResponses,
            AiProviderCatalog.GetRequired("yandex").Protocol);
        Assert.Equal(
            AiProviderProtocol.GigaChat,
            AiProviderCatalog.GetRequired("gigachat").Protocol);
    }

    [Fact]
    public void CredentialIdContainsProviderButNeverSecret()
    {
        string id = WindowsCredentialManagerAiStore.BuildCredentialId("OpenAI");

        Assert.Equal("provider.openai", id);
        Assert.Throws<ArgumentException>(() =>
            WindowsCredentialManagerAiStore.BuildCredentialId("bad/provider"));
    }
}
