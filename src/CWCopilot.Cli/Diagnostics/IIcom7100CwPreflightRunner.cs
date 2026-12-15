namespace CWCopilot.Cli.Diagnostics;

public interface IIcom7100CwPreflightRunner
{
    Task<Icom7100CwPreflightExecution> RunAsync(
        string portName,
        int baudRate,
        string outputDirectory,
        CancellationToken cancellationToken = default);
}
