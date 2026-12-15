using System.Reflection;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.ViewModels;
using CWCopilot.Storage.Credentials;

namespace CWCopilot.UnitTests;

public sealed class ServerAiSettingsPresentationTests
{
    [Fact]
    public async Task SettingsEditUsesServerStoreAndNeverLooksUpLocalCredentials()
    {
        ISettingsServerApi client = DispatchProxy.Create<ISettingsServerApi, SettingsServerProxy>();
        SettingsServerProxy proxy = (SettingsServerProxy)(object)client;
        using SettingsWindowViewModel model = new(client, aiCredentialStore: new ForbiddenCredentials());
        await model.LoadAsync();
        Assert.True(model.LastOperationSucceeded);
        Assert.Equal("9", model.AiMaximumHistoryTurnsText);
        model.AiMaximumHistoryTurnsText = "11";
        model.SetPendingAiApiKey("synthetic-key");
        await model.SaveAiAsync();
        Assert.True(model.LastOperationSucceeded);
        Assert.Equal(11, proxy.Configuration.Settings.MaximumHistoryTurns);
        Assert.Equal("synthetic-key", proxy.LastSave?.ApiKey);
        Assert.Equal("initial", proxy.LastSave?.ExpectedRevision);
        Assert.True(proxy.Configuration.HasCredential);
        Assert.Equal(0, proxy.HardwareWrites);
    }

    [Fact]
    public async Task ChangingProviderDoesNotUseAnotherProvidersUnsavedKey()
    {
        ISettingsServerApi client = DispatchProxy.Create<ISettingsServerApi, SettingsServerProxy>();
        SettingsServerProxy proxy = (SettingsServerProxy)(object)client;
        using SettingsWindowViewModel model = new(client, aiCredentialStore: new ForbiddenCredentials());
        await model.LoadAsync();
        model.AiProviderId = "openai";
        model.SetPendingAiApiKey("synthetic-previous-provider");
        model.AiProviderId = "anthropic";
        await model.TestAiConnectionAsync();
        Assert.True(model.LastOperationSucceeded);
        Assert.NotNull(proxy.LastTest);
        Assert.Null(proxy.LastTest.ApiKey);
    }

    [Fact]
    public async Task ServerConversationPolicyRoundTripsAndFormalStyleSkipsTheProvider()
    {
        ISettingsServerApi client = DispatchProxy.Create<ISettingsServerApi, SettingsServerProxy>();
        SettingsServerProxy proxy = (SettingsServerProxy)(object)client;
        proxy.SupportsPolicy = true;
        using SettingsWindowViewModel model = new(client, aiCredentialStore: new ForbiddenCredentials());
        await model.LoadAsync();
        Assert.True(model.SupportsAiPolicy);
        model.AiConversationStyle = "custom";
        model.AiRequestLimit = "4";
        model.AiOutputLimit = "128";
        model.AiRetryLimit = "0";
        Assert.True(model.UsesCustomInstructions);
        await model.SaveAiAsync();
        Assert.False(model.LastOperationSucceeded);
        Assert.Null(proxy.LastSave);
        model.AiCustomInstructions = "Обсуждай только учебную связь.";
        await model.SaveAiAsync();
        Assert.True(model.LastOperationSucceeded, model.StatusMessage);
        AgentAiSettings saved = proxy.Configuration.Settings;
        Assert.Equal(("custom", model.AiCustomInstructions, 4, 128, 0),
            (saved.ConversationStyle, saved.CustomInstructions, saved.MaximumRequestsPerSession,
             saved.MaximumOutputTokens, saved.MaximumRetries));
        model.AiConversationStyle = "formal";
        Assert.False(model.UsesAiProvider);
        await model.TestAiConnectionAsync();
        Assert.True(model.LastOperationSucceeded);
        Assert.Null(proxy.LastTest);
    }

    [Fact]
    public async Task ApiTestAndDeleteRunOnStationAndDeleteDoesNotSendPendingKey()
    {
        ISettingsServerApi client = DispatchProxy.Create<ISettingsServerApi, SettingsServerProxy>();
        SettingsServerProxy proxy = (SettingsServerProxy)(object)client;
        using SettingsWindowViewModel model = new(client, aiCredentialStore: new ForbiddenCredentials());
        await model.LoadAsync();
        model.SetPendingAiApiKey("synthetic-new-key");
        await model.TestAiConnectionAsync();
        Assert.True(model.LastOperationSucceeded);
        Assert.Equal("synthetic-new-key", proxy.LastTest?.ApiKey);
        Assert.Null(proxy.LastSave);
        await model.DeleteAiKeyAsync();
        Assert.True(model.LastOperationSucceeded);
        Assert.True(proxy.LastSave!.DeleteCredential);
        Assert.Null(proxy.LastSave.ApiKey);
    }

    [Fact]
    public async Task ReadOnlyObserverCanReadAiSettingsButCannotTestOrDeleteCredential()
    {
        ISettingsServerApi client = DispatchProxy.Create<ISettingsServerApi, SettingsServerProxy>();
        SettingsServerProxy proxy = (SettingsServerProxy)(object)client;
        proxy.Role = "Viewer";
        using SettingsWindowViewModel model = new(client, aiCredentialStore: new ForbiddenCredentials(), readOnlyStation: true);
        await model.LoadAsync();
        Assert.True(model.LastOperationSucceeded);
        Assert.False(model.CanEditAiSettings);
        await model.DeleteAiKeyAsync();
        Assert.False(model.LastOperationSucceeded);
        await model.TestAiConnectionAsync();
        Assert.False(model.LastOperationSucceeded);
        Assert.Null(proxy.LastSave);
        Assert.Null(proxy.LastTest);
    }

    public interface ISettingsServerApi : IAgentApiClient, IAgentAiSettingsClient;

    public class SettingsServerProxy : DispatchProxy
    {
        public string Role { get; set; } = "Robot";
        public bool SupportsPolicy { get; set; }
        public int HardwareWrites { get; private set; }
        public AgentAiSettingsResponse Configuration { get; private set; } = new(new(MaximumHistoryTurns: 9), true, "initial");
        public UpdateAgentAiSettingsRequest? LastSave { get; private set; }
        public TestAgentAiSettingsRequest? LastTest { get; private set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IAgentApiClient.GetHealthAsync):
                    return Task.FromResult(new AgentHealthResponse(
                    AgentProtocol.Version, "synthetic", "Healthy", DateTimeOffset.UnixEpoch,
                    DateTimeOffset.UnixEpoch, Role, SupportsPolicy ? [AgentCapability.AiSettings, AgentCapability.AiConversationPolicy] : [AgentCapability.AiSettings]));
                case nameof(IAgentApiClient.GetSettingsAsync):
                    return Task.FromResult(new AgentSettingsResponse(
                    new("XX0TEST", null, null, null, null, null), new("Synthetic radio", null, 19200, null, false, [])));
                case nameof(IAgentApiClient.GetHardwareDiscoveryAsync): return Task.FromResult(new AgentHardwareDiscoveryResponse([], [], null, 19200, null));
                case nameof(IAgentApiClient.GetDiagnosticsAsync): return Task.FromResult(new AgentDiagnosticsResponse([]));
                case nameof(IAgentAiSettingsClient.GetAiSettingsAsync): return Task.FromResult(Configuration);
                case nameof(IAgentAiSettingsClient.UpdateAiSettingsAsync):
                    LastSave = (UpdateAgentAiSettingsRequest)args![0]!;
                    Configuration = new(LastSave.Settings, !LastSave.DeleteCredential, "saved");
                    return Task.FromResult(Configuration);
                case nameof(IAgentAiSettingsClient.TestAiSettingsAsync):
                    LastTest = (TestAgentAiSettingsRequest)args![0]!;
                    return Task.FromResult(new AgentAiTestResponse(0.1, 8));
                default:
                    HardwareWrites++;
                    throw new InvalidOperationException("Unexpected API call: " + targetMethod?.Name);
            }
        }
    }

    private sealed class ForbiddenCredentials : IAiCredentialStore
    {
        public void Save(string credentialId, string secret) => throw new InvalidOperationException("Local credential write");
        public string? Read(string credentialId) => throw new InvalidOperationException("Local credential read");
        public bool Exists(string credentialId) => throw new InvalidOperationException("Local credential lookup");
        public void Delete(string credentialId) => throw new InvalidOperationException("Local credential delete");
    }
}
