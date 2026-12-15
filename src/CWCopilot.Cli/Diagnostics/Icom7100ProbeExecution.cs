using CWCopilot.Radio.Icom;

namespace CWCopilot.Cli.Diagnostics;

public sealed record Icom7100ProbeExecution(
    bool Success,
    string LogPath,
    Icom7100ProbeResult? Result,
    string? Error);

