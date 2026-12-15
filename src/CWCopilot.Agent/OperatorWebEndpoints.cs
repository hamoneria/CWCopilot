namespace CWCopilot.Agent;

/// <summary>Панель оператора на том же HTTP listener и с теми же правами, что остальные клиенты.</summary>
public static class OperatorWebEndpoints
{
    private static readonly Dictionary<string, string> Assets = new(StringComparer.Ordinal)
    {
        ["/operator/"] = "index.html",
        ["/operator/index.html"] = "index.html",
        ["/operator/app.js"] = "app.js",
        ["/operator/protocol.mjs"] = "protocol.mjs",
        ["/operator/language.mjs"] = "language.mjs",
        ["/operator/catalog.mjs"] = "catalog.mjs",
        ["/operator/audio.mjs"] = "audio.mjs",
        ["/operator/ai-settings.mjs"] = "ai-settings.mjs",
        ["/operator/style.css"] = "style.css"
    };

    public static bool IsPublicAsset(HttpRequest request) => HttpMethods.IsGet(request.Method) &&
        (request.Path == "/operator" || Assets.ContainsKey(request.Path.Value ?? string.Empty));

    public static bool IsBrowserOriginAllowed(HttpRequest request, bool authenticated = false)
    {
        string origin = request.Headers.Origin.ToString();
        if (request.Headers["Sec-Fetch-Site"].ToString() == "cross-site") return false;
        if (string.IsNullOrEmpty(origin)) return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? supplied) ||
            !Uri.TryCreate($"{request.Scheme}://{request.Host}", UriKind.Absolute, out Uri? current) ||
            supplied.Scheme is not ("http" or "https") || supplied.Host != current.Host ||
            supplied.UserInfo.Length != 0 || supplied.AbsolutePath != "/" || supplied.Query.Length != 0 || supplied.Fragment.Length != 0)
            return false;
        // При явной аутентификации разрешаем TLS termination с сохранённым внешним Host.
        return authenticated
            ? request.Host.Port is null || supplied.Port == request.Host.Port
            : supplied.Scheme == current.Scheme && supplied.Port == current.Port;
    }

    public static bool HasExplicitCredential(HttpRequest request, AgentOptions options)
    {
        string supplied = request.Headers[CWCopilot.Contracts.AgentProtocol.AccessTokenHeaderName].ToString();
        return !string.IsNullOrEmpty(supplied) && AgentAccessAuthenticator.Authenticate(options, supplied) is not null;
    }

    public static bool IsBrowserHostAllowed(HttpContext context, AgentOptions options, bool authenticated)
    {
        HttpRequest request = context.Request;
        if (IsPublicAsset(request) || authenticated ||
            (request.Headers.Origin.Count == 0 && request.Headers["Sec-Fetch-Site"].Count == 0)) return true;
        string host = request.Host.Host.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return context.Connection.LocalIpAddress is { } local && (System.Net.IPAddress.IsLoopback(local) ||
                local.IsIPv4MappedToIPv6 && System.Net.IPAddress.IsLoopback(local.MapToIPv4()));
        if (System.Net.IPAddress.TryParse(host, out System.Net.IPAddress? address))
            return context.Connection.LocalIpAddress is { } local && address.MapToIPv6().Equals(local.MapToIPv6());
        string machine = Environment.MachineName;
        string domain = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().DomainName;
        return host.Equals(machine, StringComparison.OrdinalIgnoreCase) ||
            host.Equals(machine + ".local", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(domain) && host.Equals(machine + "." + domain, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(options.BrowserHostName) && host.Equals(options.BrowserHostName, StringComparison.OrdinalIgnoreCase));
    }

    public static IEndpointRouteBuilder MapOperatorWeb(this IEndpointRouteBuilder endpoints)
    {
        foreach ((string route, string file) in Assets)
        {
            endpoints.MapGet(route, (HttpContext context) =>
            {
                if (context.Request.Path == "/operator") return (IResult)Results.Redirect("/operator/");
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.Append("Content-Security-Policy",
                    "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'");
                Stream? stream = typeof(OperatorWebEndpoints).Assembly.GetManifestResourceStream("CWCopilot.OperatorWeb." + file);
                if (stream is null) return (IResult)Results.NotFound();
                string type = file.EndsWith(".css", StringComparison.Ordinal) ? "text/css" :
                    file.EndsWith(".html", StringComparison.Ordinal) ? "text/html" : "text/javascript";
                return Results.Stream(stream, type + "; charset=utf-8");
            });
        }
        return endpoints;
    }
}
