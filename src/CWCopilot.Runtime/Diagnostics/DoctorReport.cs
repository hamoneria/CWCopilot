namespace CWCopilot.Runtime.Diagnostics;

public sealed record DoctorReport(
    DateTimeOffset GeneratedAt,
    string ApplicationVersion,
    string OperatingSystem,
    string ProcessArchitecture,
    string Runtime,
    IReadOnlyList<DoctorCheck> Checks,
    IReadOnlyList<string> SerialPorts,
    IReadOnlyList<DoctorAudioDevice> AudioDevices,
    IReadOnlyList<string> Recommendations)
{
    public bool HasFailures => Checks.Any(static check => check.Status == DoctorCheckStatus.Failed);

    public bool HasWarnings => Checks.Any(static check => check.Status == DoctorCheckStatus.Warning);
}
