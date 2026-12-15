using CWCopilot.Audio.Analysis;

namespace CWCopilot.Cli.Diagnostics;

public sealed record AudioCwMonitorExecution(
    bool Success,
    string LogPath,
    IReadOnlyList<CwAudioDecodeResult> Messages,
    string? Error,
    bool WasCancelled = false);
