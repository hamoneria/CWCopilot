namespace CWCopilot.SimulatorHost;

public sealed class SimulatorApiException(
    int statusCode,
    string errorCode,
    string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    public string ErrorCode { get; } = errorCode;
}
