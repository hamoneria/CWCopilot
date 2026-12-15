using CWCopilot.Domain.Radio;

namespace CWCopilot.Radio.Simulation;

public sealed class SimulatedRadio : IRadioDriver
{
    private readonly object _syncRoot = new();
    private bool _isConnected;
    private bool _isDisposed;
    private RadioFrequency _frequency = new(14_060_000);
    private RadioMode _mode = RadioMode.Cw;

    public string Id => "simulated-radio";

    public string DisplayName => "Simulated radio (RX only)";

    public ValueTask ConnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _isConnected = true;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DisconnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _isConnected = false;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<RadioState> GetStateAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_syncRoot)
        {
            EnsureConnected();
            return ValueTask.FromResult(
                new RadioState(true, _frequency, _mode, IsTransmitting: false));
        }
    }

    public ValueTask SetFrequencyAsync(
        RadioFrequency frequency,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_syncRoot)
        {
            EnsureConnected();
            _frequency = frequency;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask SetModeAsync(
        RadioMode mode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_syncRoot)
        {
            EnsureConnected();
            _mode = mode;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        lock (_syncRoot)
        {
            _isConnected = false;
            _isDisposed = true;
        }

        return ValueTask.CompletedTask;
    }

    private void EnsureConnected()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (!_isConnected)
        {
            throw new InvalidOperationException("Radio is not connected.");
        }
    }
}

