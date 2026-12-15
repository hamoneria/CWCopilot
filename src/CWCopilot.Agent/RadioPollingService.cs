namespace CWCopilot.Agent;

public sealed class RadioPollingService(Icom7100AgentRadioSession radioSession) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using PeriodicTimer timer = new(TimeSpan.FromSeconds(2));
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                if (radioSession.IsConnected)
                {
                    await radioSession.RefreshAsync(stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal background polling completion during Agent shutdown.
        }
    }
}
