using CWCopilot.Radio.Icom;

namespace CWCopilot.Cli.Diagnostics;

public sealed record Icom7100CwPreflightExecution(
    bool Success,
    string LogPath,
    Icom7100CwState? State,
    string? Error);
