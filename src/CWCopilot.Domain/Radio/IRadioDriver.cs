namespace CWCopilot.Domain.Radio;

/// <summary>
/// Controls receiver state. CW transmission uses a separate contract so that
/// opening a CAT connection never grants TX permission by itself.
/// </summary>
public interface IRadioDriver : IAsyncDisposable
{
    string Id { get; }

    string DisplayName { get; }

    ValueTask ConnectAsync(CancellationToken cancellationToken = default);

    ValueTask DisconnectAsync(CancellationToken cancellationToken = default);

    ValueTask<RadioState> GetStateAsync(CancellationToken cancellationToken = default);

    ValueTask SetFrequencyAsync(
        RadioFrequency frequency,
        CancellationToken cancellationToken = default);

    ValueTask SetModeAsync(
        RadioMode mode,
        CancellationToken cancellationToken = default);
}
