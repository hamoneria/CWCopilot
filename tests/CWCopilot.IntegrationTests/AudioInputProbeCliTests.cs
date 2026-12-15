using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;
using CWCopilot.Audio.Signal;
using CWCopilot.Cli;
using CWCopilot.Cli.Diagnostics;
using CWCopilot.Radio.Discovery;

namespace CWCopilot.IntegrationTests;

public sealed class AudioInputProbeCliTests
{
    [Fact]
    public async Task ProbeUsesExplicitInputAndPrintsSignalLevels()
    {
        StringWriter output = new();
        AudioDeviceInfo input = new(
            "synthetic-device-id",
            "Synthetic USB audio input",
            AudioDeviceFlow.Input,
            isDefault: true);
        FakeAudioInputProbeRunner runner = new();

        int exitCode = await CliApplication.RunAsync(
            ["audio", "probe", "--input", "1", "--seconds", "5"],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery([input]),
            probeRunner: null,
            audioProbeRunner: runner);

        string text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Same(input, runner.Device);
        Assert.Equal(TimeSpan.FromSeconds(5), runner.Duration);
        Assert.Contains("Synthetic USB audio input", text, StringComparison.Ordinal);
        Assert.Contains("48000 Hz", text, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-device-id", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProbeRejectsUnknownInputIndexWithoutCapture()
    {
        StringWriter output = new();
        FakeAudioInputProbeRunner runner = new();

        int exitCode = await CliApplication.RunAsync(
            ["audio", "probe", "--input", "2"],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery([]),
            probeRunner: null,
            audioProbeRunner: runner);

        Assert.Equal(2, exitCode);
        Assert.Null(runner.Device);
        Assert.Contains("was not found", output.ToString(), StringComparison.Ordinal);
    }

    private sealed class FakeAudioInputProbeRunner : IAudioInputProbeRunner
    {
        public AudioDeviceInfo? Device { get; private set; }

        public TimeSpan Duration { get; private set; }

        public Task<AudioInputProbeExecution> RunAsync(
            AudioDeviceInfo device,
            TimeSpan duration,
            string outputDirectory,
            CancellationToken cancellationToken = default)
        {
            Device = device;
            Duration = duration;
            WasapiInputProbeResult result = new(
                48_000,
                2,
                16,
                AudioSampleEncoding.PcmInteger,
                duration,
                960_000,
                new AudioSignalSnapshot(480_000, 0.5f, 0.1, 0));
            return Task.FromResult(
                new AudioInputProbeExecution(
                    true,
                    "synthetic-audio-probe.log",
                    "synthetic-audio.wav",
                    result,
                    ToneAnalysis: null,
                    Error: null));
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
