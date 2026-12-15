using CWCopilot.Domain.Telegraphy;
using CWCopilot.Domain.Transmission;

namespace CWCopilot.Radio.Simulation;

public sealed class SimulatedCwKeyer : ICwKeyer
{
    private readonly object _syncRoot = new();
    private readonly List<MorseKeyingPlan> _sentPlans = [];
    private CancellationTokenSource? _activeTransmission;
    private bool _isDisposed;

    public string DisplayName => "Simulated CW keyer (no hardware)";

    public bool IsHardware => false;

    public IReadOnlyList<MorseKeyingPlan> SentPlans
    {
        get
        {
            lock (_syncRoot)
            {
                return _sentPlans.ToArray();
            }
        }
    }

    public async Task SendAsync(
        MorseKeyingPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        CancellationTokenSource transmission;
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_activeTransmission is not null)
            {
                throw new InvalidOperationException("A CW transmission is already active.");
            }

            transmission = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeTransmission = transmission;
        }

        try
        {
            transmission.Token.ThrowIfCancellationRequested();
            await Task.Yield();
            transmission.Token.ThrowIfCancellationRequested();
            lock (_syncRoot)
            {
                _sentPlans.Add(plan);
            }
        }
        finally
        {
            lock (_syncRoot)
            {
                if (ReferenceEquals(_activeTransmission, transmission))
                {
                    _activeTransmission = null;
                }
            }

            transmission.Dispose();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _activeTransmission?.Cancel();
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        lock (_syncRoot)
        {
            if (_isDisposed)
            {
                return ValueTask.CompletedTask;
            }

            _isDisposed = true;
            _activeTransmission?.Cancel();
        }

        return ValueTask.CompletedTask;
    }
}
