using CWCopilot.Domain.Radio;

namespace CWCopilot.Cli.Diagnostics;

public interface IIcom7100CwTransmitTestRunner
{
    Task<Icom7100CwTransmitTestExecution> RunAsync(
        string portName,
        int baudRate,
        RadioFrequency frequency,
        string message,
        int wordsPerMinute,
        string outputDirectory,
        CancellationToken cancellationToken = default);
}
