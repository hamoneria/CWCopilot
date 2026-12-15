namespace CWCopilot.AI;

public sealed record AiSessionPolicyOptions(string ConversationStyle = "chat", string? CustomInstructions = null,
    int MaximumRequestsPerSession = 20, int MaximumOutputTokens = 256, int MaximumRetries = 1)
{
    public override string ToString() => $"AiSessionPolicyOptions {{ ConversationStyle = {ConversationStyle}, " +
        $"CustomInstructionsLength = {CustomInstructions?.Length ?? 0}, MaximumRequestsPerSession = {MaximumRequestsPerSession}, " +
        $"MaximumOutputTokens = {MaximumOutputTokens}, MaximumRetries = {MaximumRetries} }}";
}

public sealed record AiProviderAttempt(int RequestsUsed, int RequestsRemaining, string Code);

/// <summary>Один лимит на подтверждённую сессию, включая повторные запросы и все окна расписания.</summary>
public sealed class AiSessionPolicyProvider : IAiConversationProvider, IDisposable
{
    private readonly IAiConversationProvider _inner;
    private readonly AiSessionPolicyOptions _options;
    private readonly Func<AiProviderAttempt, CancellationToken, ValueTask>? _observer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _used;

    public AiSessionPolicyProvider(IAiConversationProvider inner, AiSessionPolicyOptions options,
        Func<AiProviderAttempt, CancellationToken, ValueTask>? observer = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(options);
        if (options.ConversationStyle is not ("formal" or "chat" or "custom") ||
            options.MaximumRequestsPerSession is < 1 or > 100 || options.MaximumOutputTokens is < 64 or > 2048 ||
            options.MaximumRetries is < 0 or > 2 || options.CustomInstructions?.Length > 1000 ||
            options.ConversationStyle == "custom" && string.IsNullOrWhiteSpace(options.CustomInstructions))
            throw new ArgumentOutOfRangeException(nameof(options));
        _inner = inner;
        _options = options;
        _observer = observer;
    }

    public string ProviderId => _inner.ProviderId;
    public bool UsesNetwork => _inner.UsesNetwork;
    public int RequestsUsed => Volatile.Read(ref _used);
    public int RequestsRemaining => _options.MaximumRequestsPerSession - RequestsUsed;

    public async Task<AiProviderReply> GenerateReplyAsync(AiReplyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_options.ConversationStyle == "formal")
            throw new AiProviderException("formal_templates_only", "Формальный обмен выполняется шаблонами QSO без запроса AI.");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_used >= _options.MaximumRequestsPerSession)
                {
                    await ReportAsync("ai_request_limit_reached", cancellationToken).ConfigureAwait(false);
                    throw new AiProviderException("ai_request_limit_reached", "Достигнут лимит запросов AI этой сессии.");
                }
                Interlocked.Increment(ref _used);
                // Сохранение счётчика происходит до сетевого вызова; отказ сохранения не отправляет данные.
                await ReportAsync(attempt == 0 ? "ai_request_started" : "ai_request_retry", cancellationToken).ConfigureAwait(false);
                try
                {
                    return await _inner.GenerateReplyAsync(request with
                    {
                        MaximumOutputTokens = _options.MaximumOutputTokens,
                        CustomInstructions = _options.ConversationStyle == "custom" ? _options.CustomInstructions : null
                    }, cancellationToken).ConfigureAwait(false);
                }
                catch (AiProviderException exception) when (IsTransient(exception) && attempt < _options.MaximumRetries)
                {
                    await ReportAsync(SafeCode(exception.Code), cancellationToken).ConfigureAwait(false);
                    if (_used < _options.MaximumRequestsPerSession)
                        await Task.Delay(TimeSpan.FromMilliseconds(250 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                }
                catch (AiProviderException exception)
                {
                    string code = SafeCode(exception.Code);
                    await ReportAsync(code, cancellationToken).ConfigureAwait(false);
                    // Ни содержимое ответа, ни секреты из стороннего исключения не попадают в статус.
                    throw new AiProviderException(code, "Запрос AI не выполнен; проверьте статус провайдера и настройки.");
                }
            }
        }
        finally { _gate.Release(); }
    }

    public static string SafeCode(string code) => code switch
    {
        "ai_request_limit_reached" or "authentication_failed" or "endpoint_not_found" or "rate_limited" or
        "provider_timeout" or "request_timeout" or "network_failure" or "provider_unavailable" or
        "provider_rejected_request" or "invalid_response" or "response_too_large" or "request_too_large" or
        "redirect_blocked" or "request_uri_unsafe" => code,
        _ => "provider_failure"
    };

    private static bool IsTransient(AiProviderException exception) => exception.Code is
        "rate_limited" or "provider_unavailable" or "network_failure" or "request_timeout" or "provider_timeout";

    private ValueTask ReportAsync(string code, CancellationToken token) =>
        _observer?.Invoke(new(RequestsUsed, RequestsRemaining, code), token) ?? ValueTask.CompletedTask;

    public void Dispose() => _gate.Dispose();
}
