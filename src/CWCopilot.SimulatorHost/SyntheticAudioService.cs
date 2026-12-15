namespace CWCopilot.SimulatorHost;

public sealed class SyntheticAudioService(
    SimulatorState state,
    TimeProvider timeProvider) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(
            TimeSpan.FromMilliseconds(40),
            timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            state.PublishAudioVisualization();
        }
    }
}
