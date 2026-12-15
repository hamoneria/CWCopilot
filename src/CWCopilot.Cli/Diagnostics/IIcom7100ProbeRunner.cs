namespace CWCopilot.Cli.Diagnostics;

public interface IIcom7100ProbeRunner
{
    Task<Icom7100ProbeExecution> RunAsync(
        string portName,
        int baudRate,
        string outputDirectory,
        CancellationToken cancellationToken = default);
}

