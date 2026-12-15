using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace CWCopilot.Audio.Discovery;

public sealed class WasapiAudioDeviceDiscovery : IAudioDeviceDiscovery
{
    public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices()
    {
        using MMDeviceEnumerator enumerator = new();
        List<AudioDeviceInfo> devices = [];

        AddDevices(enumerator, DataFlow.Capture, AudioDeviceFlow.Input, devices);
        AddDevices(enumerator, DataFlow.Render, AudioDeviceFlow.Output, devices);

        return devices
            .OrderBy(static device => device.Flow)
            .ThenByDescending(static device => device.IsDefault)
            .ThenBy(static device => device.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static void AddDevices(
        MMDeviceEnumerator enumerator,
        DataFlow dataFlow,
        AudioDeviceFlow deviceFlow,
        List<AudioDeviceInfo> target)
    {
        string? defaultDeviceId = GetDefaultDeviceId(enumerator, dataFlow);

        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(dataFlow, DeviceState.Active))
        {
            using (device)
            {
                target.Add(
                    new AudioDeviceInfo(
                        device.ID,
                        device.FriendlyName,
                        deviceFlow,
                        string.Equals(device.ID, defaultDeviceId, StringComparison.Ordinal)));
            }
        }
    }

    private static string? GetDefaultDeviceId(
        MMDeviceEnumerator enumerator,
        DataFlow dataFlow)
    {
        try
        {
            using MMDevice device = enumerator.GetDefaultAudioEndpoint(dataFlow, Role.Console);
            return device.ID;
        }
        catch (COMException)
        {
            return null;
        }
    }
}
