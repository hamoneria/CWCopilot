namespace CWCopilot.Agent;

/// <summary>STOP отменяет автомат немедленно, без ожидания интерфейса и без зависимости от сервиса сессий.</summary>
public sealed class AgentAutomationCancellation
{
    private readonly object _sync = new();
    private CancellationTokenSource? _source;
    private long _generation;
    public long Generation { get { lock (_sync) return _generation; } }

    public IDisposable Register(CancellationTokenSource source, long expectedGeneration)
    {
        lock (_sync)
        {
            if (_source is not null) throw new InvalidOperationException("Автомат станции уже запущен.");
            _source = source;
            if (expectedGeneration != _generation) source.Cancel();
            return new Registration(this, source);
        }
    }

    public void Cancel()
    {
        lock (_sync)
        {
            _generation++;
            _source?.Cancel();
        }
    }

    private sealed class Registration(AgentAutomationCancellation owner, CancellationTokenSource source) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._sync)
                if (ReferenceEquals(owner._source, source)) owner._source = null;
        }
    }
}
