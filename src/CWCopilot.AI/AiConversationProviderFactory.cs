using System.Diagnostics;

namespace CWCopilot.AI;

public sealed class AiConversationProviderHandle : IDisposable
{
    private readonly IDisposable? _resource;
    private bool _disposed;

    internal AiConversationProviderHandle(
        IAiConversationProvider provider,
        IDisposable? resource = null)
    {
        Provider = provider;
        _resource = resource;
    }

    public IAiConversationProvider Provider { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        (Provider as IDisposable)?.Dispose();
        _resource?.Dispose();
    }
}

public sealed class AiConversationProviderFactory
{
    private readonly Func<IAiHttpTransport> _transportFactory;

    public AiConversationProviderFactory(Func<IAiHttpTransport>? transportFactory = null) =>
        _transportFactory = transportFactory ?? (() => new SafeAiHttpTransport());

    public AiConversationProviderHandle Create(AiProviderClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        AiProviderDescriptor descriptor = AiProviderCatalog.GetRequired(options.ProviderId);
        if (descriptor.Protocol == AiProviderProtocol.Offline)
        {
            return new AiConversationProviderHandle(new OfflineDeterministicAiProvider());
        }

        Uri endpoint = AiEndpointPolicy.Resolve(descriptor, options.Endpoint);
        string? credential = descriptor.Authentication switch
        {
            AiProviderAuthentication.None => null,
            AiProviderAuthentication.OptionalBearerToken =>
                AiHttpProviderHelpers.OptionalCredential(options.Credential),
            _ => AiHttpProviderHelpers.RequireCredential(options.Credential)
        };
        IAiHttpTransport transport = _transportFactory();
        try
        {
            IAiConversationProvider provider = descriptor.Protocol switch
            {
                AiProviderProtocol.OpenAiCompatible =>
                    new OpenAiCompatibleConversationProvider(
                        descriptor.Id,
                        options.Model,
                        endpoint,
                        credential,
                        transport,
                        useModernTokenLimit: descriptor.Id == "openai"),
                AiProviderProtocol.AnthropicMessages =>
                    new AnthropicConversationProvider(
                        options.Model,
                        endpoint,
                        credential,
                        transport),
                AiProviderProtocol.YandexResponses =>
                    new YandexConversationProvider(
                        options.Model,
                        endpoint,
                        credential,
                        transport),
                AiProviderProtocol.GigaChat =>
                    new GigaChatConversationProvider(
                        options.Model,
                        endpoint,
                        credential,
                        options.GigaChatScope,
                        transport),
                _ => throw new AiProviderException(
                    "protocol_not_supported",
                    "The selected AI provider protocol is not supported.")
            };
            return new AiConversationProviderHandle(provider, transport as IDisposable);
        }
        catch
        {
            (transport as IDisposable)?.Dispose();
            throw;
        }
    }
}

public sealed class AiProviderConnectionTester
{
    private readonly AiConversationProviderFactory _factory;

    public AiProviderConnectionTester(AiConversationProviderFactory? factory = null) =>
        _factory = factory ?? new AiConversationProviderFactory();

    public async Task<AiProviderConnectionResult> TestAsync(
        AiProviderClientOptions options,
        CancellationToken cancellationToken = default)
    {
        using AiConversationProviderHandle handle = _factory.Create(options);
        AiReplyRequest request = new(
            AiConversationMode.Chat,
            "XX0TEST",
            "XX1TEST",
            "XX0TEST DE XX1TEST TEST BK",
            [],
            [],
            24);
        Stopwatch stopwatch = Stopwatch.StartNew();
        AiProviderReply reply = await handle.Provider.GenerateReplyAsync(request, cancellationToken)
            .ConfigureAwait(false);
        stopwatch.Stop();
        return new AiProviderConnectionResult(
            handle.Provider.ProviderId,
            stopwatch.Elapsed,
            reply.Body?.Length ?? 0);
    }
}
