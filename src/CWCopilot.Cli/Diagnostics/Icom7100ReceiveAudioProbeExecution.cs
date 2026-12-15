using CWCopilot.Radio.Icom;

namespace CWCopilot.Cli.Diagnostics;

public sealed record Icom7100ReceiveAudioProbeExecution(
    bool Success,
    string CatLogPath,
    AudioInputProbeExecution? Audio,
    Icom7100ReceiveState? InitialState,
    Icom7100ReceiveState? ConfiguredState,
    IReadOnlyList<Icom7100CwScanPoint> ScanPoints,
    string? ScanWaveFilePath,
    bool RestoreSucceeded,
    string? Error,
    string? RestoreError);
