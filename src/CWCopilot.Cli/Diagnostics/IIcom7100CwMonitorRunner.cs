using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Discovery;
using CWCopilot.Domain.Radio;

namespace CWCopilot.Cli.Diagnostics;

public interface IIcom7100CwMonitorRunner
{
    Task<Icom7100CwMonitorExecution> RunAsync(
        string portName,
        int baudRate,
        AudioDeviceInfo device,
        TimeSpan duration,
        string outputDirectory,
        RadioFrequency frequency,
        RadioMode mode,
        Func<CwAudioDecodeResult, ValueTask>? onMessage = null,
        CancellationToken cancellationToken = default);
}
