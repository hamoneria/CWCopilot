namespace CWCopilot.Audio.Diagnostics;

public sealed record WasapiInputProbeOptions
{
    public WasapiInputProbeOptions(
        string deviceId,
        TimeSpan duration,
        string waveFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(waveFilePath);

        DeviceId = deviceId;
        Duration = duration;
        WaveFilePath = waveFilePath;
    }

    public string DeviceId { get; }

    public TimeSpan Duration { get; }

    public string WaveFilePath { get; }
}

