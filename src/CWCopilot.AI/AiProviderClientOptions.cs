namespace CWCopilot.AI;

public sealed record AiProviderClientOptions(
    string ProviderId,
    string? Model,
    string? Endpoint,
    string? Credential,
    string GigaChatScope = "GIGACHAT_API_PERS")
{
    public override string ToString() =>
        $"AiProviderClientOptions {{ ProviderId = {ProviderId}, " +
        $"HasModel = {!string.IsNullOrWhiteSpace(Model)}, " +
        $"HasEndpoint = {!string.IsNullOrWhiteSpace(Endpoint)}, " +
        $"HasCredential = {!string.IsNullOrWhiteSpace(Credential)}, " +
        $"GigaChatScope = {GigaChatScope} }}";
}

public sealed record AiProviderConnectionResult(
    string ProviderId,
    TimeSpan Elapsed,
    int ReplyCharacters)
{
    public override string ToString() =>
        $"AiProviderConnectionResult {{ ProviderId = {ProviderId}, " +
        $"ElapsedMilliseconds = {Elapsed.TotalMilliseconds:0}, " +
        $"ReplyCharacters = {ReplyCharacters} }}";
}

public sealed class AiProviderException : InvalidOperationException
{
    public AiProviderException(string code, string message, int? statusCode = null)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code;
        StatusCode = statusCode;
    }

    public string Code { get; }

    public int? StatusCode { get; }

    public override string ToString() =>
        $"AiProviderException {{ Code = {Code}, StatusCode = {StatusCode} }}";
}
