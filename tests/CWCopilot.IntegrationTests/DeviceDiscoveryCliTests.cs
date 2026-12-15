using CWCopilot.Audio.Discovery;
using CWCopilot.Cli;
using CWCopilot.Radio.Discovery;

namespace CWCopilot.IntegrationTests;

public sealed class DeviceDiscoveryCliTests
{
    [Fact]
    public async Task SerialCommandPrintsDiscoveredPorts()
    {
        StringWriter output = new();
        FakeSerialPortDiscovery serial = new([new SerialPortDevice("TESTPORT-A")]);

        int exitCode = await CliApplication.RunAsync(
            ["devices", "serial"],
            output,
            serial,
            new FakeAudioDeviceDiscovery([]));

        Assert.Equal(0, exitCode);
        Assert.Contains("TESTPORT-A", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AudioCommandDoesNotExposeInternalDeviceId()
    {
        StringWriter output = new();
        AudioDeviceInfo device = new(
            "synthetic-private-id",
            "Synthetic USB audio input",
            AudioDeviceFlow.Input,
            isDefault: true);

        int exitCode = await CliApplication.RunAsync(
            ["devices", "audio"],
            output,
            new FakeSerialPortDiscovery([]),
            new FakeAudioDeviceDiscovery([device]));

        string text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("Synthetic USB audio input [default]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-private-id", text, StringComparison.Ordinal);
    }

    private sealed class FakeSerialPortDiscovery(IReadOnlyList<SerialPortDevice> devices)
        : ISerialPortDiscovery
    {
        public IReadOnlyList<SerialPortDevice> Discover() => devices;
    }

    private sealed class FakeAudioDeviceDiscovery(IReadOnlyList<AudioDeviceInfo> devices)
        : IAudioDeviceDiscovery
    {
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() => devices;
    }
}
