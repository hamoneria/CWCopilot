namespace CWCopilot.Runtime.Diagnostics;

public sealed record WindowsPlatformInfo(
    bool IsWindows,
    bool IsSupported,
    string Description);
