namespace CWCopilot.Radio.Icom.Civ;

public interface ICivTransport : IAsyncDisposable
{
    ValueTask OpenAsync(CancellationToken cancellationToken = default);

    // Breaks an in-flight OS read and prepares the transport for a new exchange.
    // Hardware implementations must not wait for the normal exchange gate here:
    // this path is used by the independent TX watchdog and emergency STOP.
    ValueTask RecoverAsync(CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    Task<CivFrame> ExchangeAsync(
        CivFrame request,
        Func<CivFrame, bool> responsePredicate,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    // У индикаторов отсутствие ответа допустимо. Тайм-аут не должен закрывать порт во время CW.
    async Task<CivFrame?> TryReadIndicatorAsync(CivFrame request, Func<CivFrame, bool> responsePredicate,
        TimeSpan timeout, CancellationToken cancellationToken) =>
        await ExchangeAsync(request, responsePredicate, timeout, cancellationToken).ConfigureAwait(false);
}
