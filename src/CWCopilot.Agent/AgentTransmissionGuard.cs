using CWCopilot.Contracts;

namespace CWCopilot.Agent;

/// <summary>Серверный предел одной передачи. Не зависит от окна, потока событий или HTTP-клиента.</summary>
public sealed class AgentTransmissionGuard(OperatorLeaseManager leases, TimeProvider timeProvider) : IDisposable
{
    public static readonly TimeSpan MaximumOperationDuration =
        TimeSpan.FromSeconds(AgentProtocol.MaximumConfirmedCwDurationSeconds + 20);

    private readonly object _sync = new();
    private Transmission? _active;
    private int _stopping;
    private bool _disposed;
    private bool _shutdownRequested;

    public Transmission Begin(string leaseToken, CancellationToken requestCancellation)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shutdownRequested || _stopping != 0 || _active is not null)
                throw new InvalidOperationException("A transmission or STOP is already in progress. No command was queued.");
            if (!leases.IsOwner(leaseToken))
                throw new UnauthorizedAccessException("Operator control has expired.");
            requestCancellation.ThrowIfCancellationRequested();
            return _active = new Transmission(this, leaseToken, timeProvider.GetTimestamp(), requestCancellation);
        }
    }

    public IDisposable BeginStop()
    {
        lock (_sync)
        {
            _stopping++;
            _active?.Cancel();
            return new StopScope(this);
        }
    }

    public bool TryBeginShutdown(Func<bool> reserveIdleRadio)
    {
        ArgumentNullException.ThrowIfNull(reserveIdleRadio);
        lock (_sync)
        {
            // Сначала исключаем уже принятую HTTP-команду, включая подготовку до CAT TX.
            if (_disposed || _shutdownRequested || _stopping != 0 || _active is not null) return false;
            if (!reserveIdleRadio()) return false;
            _shutdownRequested = true;
            return true;
        }
    }

    public OperatorLeaseResponse TransferToAutomation(string token)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shutdownRequested || _stopping != 0 || _active is not null)
                throw new InvalidOperationException("Дождитесь окончания текущей передачи или STOP.");
            return leases.Transfer(token, "Автомат станции", OperatorLeaseManager.MaximumDurationSeconds);
        }
    }

    public string? TakeStopReason()
    {
        lock (_sync)
        {
            if (_active is not { StopRequested: false } active) return null;
            string? reason = !leases.IsOwner(active.LeaseToken) ? "operator control expired during TX"
                : timeProvider.GetElapsedTime(active.StartedAt) >= MaximumOperationDuration ? "server TX deadline exceeded"
                : active.Cancellation.IsCancellationRequested ? "transmission request cancelled" : null;
            if (reason is null) return null;
            active.StopRequested = true;
            active.Cancel();
            return reason;
        }
    }

    public sealed class Transmission : IDisposable
    {
        private readonly AgentTransmissionGuard _owner;
        private readonly CancellationTokenSource _source;
        internal string LeaseToken { get; }
        internal long StartedAt { get; }
        internal bool StopRequested { get; set; }
        public CancellationToken Cancellation => _source.Token;

        internal Transmission(AgentTransmissionGuard owner, string leaseToken, long startedAt, CancellationToken token)
        {
            _owner = owner;
            LeaseToken = leaseToken;
            StartedAt = startedAt;
            _source = CancellationTokenSource.CreateLinkedTokenSource(token);
        }

        internal void Cancel() => _source.Cancel();

        public void Dispose()
        {
            lock (_owner._sync)
            {
                if (!ReferenceEquals(_owner._active, this)) return;
                _owner._active = null;
                _source.Dispose();
            }
        }
    }

    private sealed class StopScope(AgentTransmissionGuard owner) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            lock (owner._sync)
            {
                if (_disposed) return;
                _disposed = true;
                owner._stopping--;
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _active?.Cancel();
            _active?.Dispose();
        }
    }
}

public sealed class AgentTransmitWatchdog(
    AgentTransmissionGuard guard,
    AgentEmergencyStopService stopService) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(100));
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                if (guard.TakeStopReason() is { } reason)
                    await stopService.ExecuteAsync(reason).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
