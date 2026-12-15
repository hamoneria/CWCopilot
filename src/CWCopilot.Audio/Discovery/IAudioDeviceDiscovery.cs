namespace CWCopilot.Audio.Discovery;

public interface IAudioDeviceDiscovery
{
    IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices();
}

