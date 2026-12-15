using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Discovery;

namespace CWCopilot.Cli.Diagnostics;

public interface IAudioCwMonitorRunner
{
    Task<AudioCwMonitorExecution> RunAsync(
        AudioDeviceInfo device,
        TimeSpan duration,
        string outputDirectory,
        Func<CwAudioDecodeResult, ValueTask>? onMessage = null,
        CancellationToken cancellationToken = default);
}
