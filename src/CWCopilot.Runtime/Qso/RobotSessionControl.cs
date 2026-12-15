namespace CWCopilot.Runtime.Qso;

public sealed class RobotSessionControl : IDisposable
{
    public void Dispose() => _handoff.Dispose();
    private int _stopAfterCurrentQso;
    private readonly CancellationTokenSource _handoff = new();
    private readonly TaskCompletionSource _handoffRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool HandoffRequested => _handoff.IsCancellationRequested;
    public CancellationToken HandoffToken => _handoff.Token;
    public Task HandoffRequestedTask => _handoffRequested.Task;
    public void RequestHandoff() { _handoff.Cancel(); _handoffRequested.TrySetResult(); }
    private readonly TaskCompletionSource _requested =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool StopAfterCurrentQsoRequested =>
        Volatile.Read(ref _stopAfterCurrentQso) != 0;

    public Task StopAfterCurrentQsoRequestedTask => _requested.Task;

    public bool RequestStopAfterCurrentQso()
    {
        bool changed = Interlocked.Exchange(ref _stopAfterCurrentQso, 1) == 0;
        _requested.TrySetResult();
        return changed;
    }
}
