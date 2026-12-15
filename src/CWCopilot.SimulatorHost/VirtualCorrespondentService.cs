namespace CWCopilot.SimulatorHost;

public sealed class VirtualCorrespondentService(SimulatorState state) :
    BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        state.ProcessAutomaticRepliesAsync(stoppingToken);
}
