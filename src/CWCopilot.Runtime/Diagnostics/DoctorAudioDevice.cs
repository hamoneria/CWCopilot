using CWCopilot.Audio.Discovery;

namespace CWCopilot.Runtime.Diagnostics;

public sealed record DoctorAudioDevice(
    string DisplayName,
    AudioDeviceFlow Flow,
    bool IsDefault);
