namespace CWCopilot.AI;

public static class AiEndpointPolicy
{
    private static readonly Uri LegacyGigaChatEndpoint = new("https://gigachat.devices.sberbank.ru/api/v1");
    public static Uri Resolve(AiProviderDescriptor provider, string? configuredEndpoint)
    {
        ArgumentNullException.ThrowIfNull(provider);
        string? endpoint = string.IsNullOrWhiteSpace(configuredEndpoint)
            ? provider.DefaultEndpoint
            : configuredEndpoint.Trim();
        if (string.IsNullOrWhiteSpace(endpoint) ||
            !Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri))
        {
            throw new AiProviderException(
                "endpoint_required",
                "The selected AI provider requires a valid API endpoint.");
        }

        ValidateUri(uri);
        if (!provider.AllowsCustomEndpoint)
        {
            Uri expected = new(provider.DefaultEndpoint!, UriKind.Absolute);
            if (!EquivalentBaseUri(uri, expected) &&
                !(provider.Id == "gigachat" && EquivalentBaseUri(uri, LegacyGigaChatEndpoint)))
            {
                throw new AiProviderException(
                    "endpoint_fixed",
                    "A cloud provider must use its official HTTPS endpoint.");
            }
        }

        return new Uri(uri.AbsoluteUri.TrimEnd('/') + '/', UriKind.Absolute);
    }

    public static Uri Append(Uri baseUri, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        return new Uri(baseUri, relativePath.TrimStart('/'));
    }

    private static void ValidateUri(Uri uri)
    {
        if (!string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new AiProviderException(
                "endpoint_unsafe",
                "The API endpoint must not contain user info, a query, or a fragment.");
        }

        if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            uri.IsLoopback)
        {
            return;
        }

        throw new AiProviderException(
            "endpoint_unsafe",
            "Plain HTTP is only allowed for a local AI server on this computer.");
    }

    private static bool EquivalentBaseUri(Uri left, Uri right) =>
        left.Scheme.Equals(right.Scheme, StringComparison.OrdinalIgnoreCase) &&
        left.Host.Equals(right.Host, StringComparison.OrdinalIgnoreCase) &&
        left.Port == right.Port &&
        left.AbsolutePath.TrimEnd('/').Equals(
            right.AbsolutePath.TrimEnd('/'),
            StringComparison.Ordinal);
}
