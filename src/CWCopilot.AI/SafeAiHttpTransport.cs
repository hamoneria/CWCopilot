using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace CWCopilot.AI;

public sealed record SafeAiHttpTransportOptions
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    public int MaximumRequestBytes { get; init; } = 64 * 1024;

    public int MaximumResponseBytes { get; init; } = 256 * 1024;
}

public interface IAiHttpTransport
{
    Task<JsonDocument> SendJsonAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken = default);
}

public sealed class SafeAiHttpTransport : IAiHttpTransport, IDisposable
{
    private readonly HttpClient _client;
    private readonly SafeAiHttpTransportOptions _options;
    private bool _disposed;

    public SafeAiHttpTransport(SafeAiHttpTransportOptions? options = null)
        : this(CreateDefaultHandler(), options)
    {
    }

    public SafeAiHttpTransport(
        HttpMessageHandler handler,
        SafeAiHttpTransportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _options = options ?? new SafeAiHttpTransportOptions();
        if (_options.Timeout <= TimeSpan.Zero ||
            _options.MaximumRequestBytes <= 0 ||
            _options.MaximumResponseBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }

        _client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("CWCopilot", "1.0"));
    }

    public async Task<JsonDocument> SendJsonAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestUri is null ||
            !request.RequestUri.IsAbsoluteUri ||
            (request.RequestUri.Scheme != Uri.UriSchemeHttps &&
             !(request.RequestUri.Scheme == Uri.UriSchemeHttp && request.RequestUri.IsLoopback)))
        {
            throw new AiProviderException(
                "request_uri_unsafe",
                "The AI request was blocked because the destination is unsafe.");
        }

        long? requestLength = request.Content?.Headers.ContentLength;
        if (requestLength > _options.MaximumRequestBytes)
        {
            throw new AiProviderException(
                "request_too_large",
                "The AI request exceeds the local size limit.");
        }

        using CancellationTokenSource timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiProviderException(
                "request_timeout",
                "The AI provider did not respond before the timeout.");
        }
        catch (HttpRequestException)
        {
            throw new AiProviderException(
                "network_failure",
                "A secure connection to the AI provider could not be established.");
        }

        using (response)
        {
            int statusCode = (int)response.StatusCode;
            if (IsRedirect(response.StatusCode))
            {
                throw new AiProviderException(
                    "redirect_blocked",
                    "The AI provider returned a redirect; forwarding the key to another address was blocked.",
                    statusCode);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new AiProviderException(
                    MapStatusCode(response.StatusCode),
                    MapStatusMessage(response.StatusCode),
                    statusCode);
            }

            if (response.Content.Headers.ContentLength > _options.MaximumResponseBytes)
            {
                throw new AiProviderException(
                    "response_too_large",
                    "The AI provider response exceeds the local size limit.",
                    statusCode);
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token)
                .ConfigureAwait(false);
            await using MemoryStream buffer = new();
            byte[] chunk = new byte[8192];
            int total = 0;
            while (true)
            {
                int read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > _options.MaximumResponseBytes)
                {
                    throw new AiProviderException(
                        "response_too_large",
                        "The AI provider response exceeds the local size limit.",
                        statusCode);
                }

                await buffer.WriteAsync(chunk.AsMemory(0, read), timeout.Token)
                    .ConfigureAwait(false);
            }

            buffer.Position = 0;
            try
            {
                return await JsonDocument.ParseAsync(buffer, cancellationToken: timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (JsonException)
            {
                throw new AiProviderException(
                    "invalid_response",
                    "The AI provider returned an unexpected response format.",
                    statusCode);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.Dispose();
    }

    private static SocketsHttpHandler CreateDefaultHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.Moved or
            HttpStatusCode.Redirect or
            HttpStatusCode.RedirectMethod or
            HttpStatusCode.TemporaryRedirect or
            HttpStatusCode.PermanentRedirect;

    private static string MapStatusCode(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "authentication_failed",
        HttpStatusCode.NotFound => "endpoint_not_found",
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => "provider_timeout",
        HttpStatusCode.TooManyRequests => "rate_limited",
        _ when (int)statusCode >= 500 => "provider_unavailable",
        _ => "provider_rejected_request"
    };

    private static string MapStatusMessage(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            "The AI provider rejected the key or the key lacks permission.",
        HttpStatusCode.NotFound =>
            "The AI endpoint or selected model was not found.",
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout =>
            "The AI provider did not process the request in time.",
        HttpStatusCode.TooManyRequests =>
            "The AI provider temporarily rate-limited requests.",
        _ when (int)statusCode >= 500 =>
            "The AI provider is temporarily unavailable.",
        _ =>
            "The AI provider rejected the request; check the model and access settings."
    };
}
