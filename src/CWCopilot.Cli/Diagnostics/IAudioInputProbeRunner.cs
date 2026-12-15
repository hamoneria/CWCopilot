using CWCopilot.Audio.Discovery;

namespace CWCopilot.Cli.Diagnostics;

public interface IAudioInputProbeRunner
{
    Task<AudioInputProbeExecution> RunAsync(
        AudioDeviceInfo device,
        TimeSpan duration,
        string outputDirectory,
        CancellationToken cancellationToken = default);
}

