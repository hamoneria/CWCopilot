using CWCopilot.Audio.Discovery;
using CWCopilot.Domain.Radio;

namespace CWCopilot.Cli.Diagnostics;

public interface IIcom7100ReceiveAudioProbeRunner
{
    Task<Icom7100ReceiveAudioProbeExecution> RunAsync(
        string portName,
        int baudRate,
        AudioDeviceInfo device,
        TimeSpan duration,
        string outputDirectory,
        RadioFrequency? requestedFrequency = null,
        RadioMode? requestedMode = null,
        CancellationToken cancellationToken = default);
}
