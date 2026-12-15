using System.Net;
using System.Text.Json;

namespace CWCopilot.Web;

public static class WebRequestPolicy
{
    public const string CommandHeaderName = "X-CWCopilot-Web-Request";
    public const string CommandHeaderValue = "1";

    public static bool IsTrustedCommand(HttpRequest request) =>
        !HttpMethods.IsPost(request.Method) ||
        string.Equals(
            request.Headers[CommandHeaderName].ToString(),
            CommandHeaderValue,
            StringComparison.Ordinal);

    public static int GetStatusCode(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } =>
            StatusCodes.Status401Unauthorized,
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } =>
            StatusCodes.Status403Forbidden,
        HttpRequestException { StatusCode: HttpStatusCode.Conflict } =>
            StatusCodes.Status409Conflict,
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest } =>
            StatusCodes.Status400BadRequest,
        HttpRequestException => StatusCodes.Status502BadGateway,
        JsonException => StatusCodes.Status502BadGateway,
        InvalidOperationException => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status500InternalServerError
    };

    public static string GetSafeMessage(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } =>
            "The Agent rejected the credential.",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } =>
            "The current role is not allowed to run this command.",
        HttpRequestException { StatusCode: HttpStatusCode.Conflict } =>
            "The command conflicts with the current Agent state.",
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest } =>
            "The Agent rejected the command parameters.",
        HttpRequestException => "The Agent is unavailable.",
        JsonException => "The Agent returned an incomplete response; reconnecting.",
        InvalidOperationException invalidOperation => invalidOperation.Message,
        _ => "Internal web-client error."
    };
}
