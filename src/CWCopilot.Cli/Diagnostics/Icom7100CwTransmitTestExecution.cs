using CWCopilot.Radio.Icom;

namespace CWCopilot.Cli.Diagnostics;

public sealed record Icom7100CwTransmitTestExecution(
    bool Success,
    string LogPath,
    Icom7100CwState? InitialState,
    Icom7100CwState? ConfiguredState,
    Icom7100CwState? RestoredState,
    bool RestoreSucceeded,
    bool WasCancelled,
    string? Error);
