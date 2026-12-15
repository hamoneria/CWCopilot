using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Discovery;
using CWCopilot.Audio.Signal;
using CWCopilot.Cli;
using CWCopilot.Cli.Diagnostics;
using CWCopilot.Radio.Discovery;

namespace CWCopilot.IntegrationTests;

public sealed class AudioCwMonitorCliTests
{
    [Fact]
    public async Task MonitorPrintsMessagesAsTheyArrive()
    {
        AudioDeviceInfo input = new(
            "synthetic-private-device-id",
            "Synthetic USB audio input",
            AudioDeviceFlow.Input,
            isDefault: true);
        FakeMonitorRunner runner = new();
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            ["audio", "monitor", "--input", "1", "--seconds", "20"],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery([input]),
            audioCwMonitorRunner: runner);

        string text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Same(input, runner.Device);
        Assert.Equal(TimeSpan.FromSeconds(20), runner.Duration);
        Assert.Contains("[00:05.000]", text, StringComparison.Ordinal);
        Assert.Contains("XX0TEST", text, StringComparison.Ordinal);
        Assert.Contains("Messages found: 1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-private-device-id", text, StringComparison.Ordinal);
    }

    private sealed class FakeMonitorRunner : IAudioCwMonitorRunner
    {
        public AudioDeviceInfo? Device { get; private set; }

        public TimeSpan Duration { get; private set; }

        public async Task<AudioCwMonitorExecution> RunAsync(
            AudioDeviceInfo device,
            TimeSpan duration,
            string outputDirectory,
            Func<CwAudioDecodeResult, ValueTask>? onMessage = null,
            CancellationToken cancellationToken = default)
        {
            Device = device;
            Duration = duration;
            CwToneAnalysisResult tone = new(
                48_000,
                1,
                TimeSpan.FromSeconds(10),
                new AudioSignalSnapshot(480_000, 0.2f, 0.05, 0),
                800,
                20,
                0.5,
                HasStableTone: true);
            CwAudioDecodeResult message = new(
                true,
                "XX0TEST",
                800,
                18,
                20,
                KeyingEvents: [],
                tone,
                StartOffset: TimeSpan.FromSeconds(5));
            if (onMessage is not null)
            {
                await onMessage(message);
            }

            return new AudioCwMonitorExecution(
                true,
                "synthetic-monitor.log",
                [message],
                Error: null);
        }
    }

    private sealed class FakeSerialPortDiscovery : ISerialPortDiscovery
    {
        public IReadOnlyList<SerialPortDevice> Discover() => [];
    }

    private sealed class FakeAudioDeviceDiscovery(IReadOnlyList<AudioDeviceInfo> devices)
        : IAudioDeviceDiscovery
    {
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() => devices;
    }
}
