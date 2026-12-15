namespace CWCopilot.Agent;

public sealed class HardwareShutdownService(
    AgentEmergencyStopService stopService,
    ILogger<HardwareShutdownService> logger) : IHostedService
{
    private static readonly Action<ILogger, Exception?> LogUnsafeShutdown =
        LoggerMessage.Define(
            LogLevel.Critical,
            new EventId(3003, "UnsafeShutdown"),
            "Agent shutdown could not confirm a safe hardware state. " +
            "Unconfirmed RX remains blocked after restart until the radio confirms receive.");

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // Закрытие процесса использует тот же ограниченный по времени STOP, что кнопка и watchdog.
        AgentEmergencyStopResult result = await stopService.ExecuteAsync("server shutdown")
            .ConfigureAwait(false);
        if (result.SafeStateConfirmed)
            AgentLogMessages.HardwareShutdownCompleted(logger);
        else
            LogUnsafeShutdown(logger, null);
    }
}
