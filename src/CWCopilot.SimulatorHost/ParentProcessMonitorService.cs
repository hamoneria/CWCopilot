using System.Diagnostics;

namespace CWCopilot.SimulatorHost;

public sealed class ParentProcessMonitorService(
    SimulatorHostOptions options,
    IHostApplicationLifetime applicationLifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.ParentProcessId is not int parentProcessId)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            if (!IsProcessRunning(parentProcessId))
            {
                applicationLifetime.StopApplication();
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken)
                .ConfigureAwait(false);
        }
    }

    private static bool IsProcessRunning(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
