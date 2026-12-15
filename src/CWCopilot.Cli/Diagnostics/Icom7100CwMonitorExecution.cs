using CWCopilot.Radio.Icom;

namespace CWCopilot.Cli.Diagnostics;

public sealed record Icom7100CwMonitorExecution(
    bool Success,
    string CatLogPath,
    AudioCwMonitorExecution? Audio,
    Icom7100ReceiveState? InitialState,
    Icom7100ReceiveState? ConfiguredState,
    bool RestoreSucceeded,
    string? Error,
    string? RestoreError);
