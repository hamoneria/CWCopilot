using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;
using CWCopilot.Audio.Signal;
using CWCopilot.Cli;
using CWCopilot.Cli.Diagnostics;
using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Discovery;
using CWCopilot.Radio.Icom;

namespace CWCopilot.IntegrationTests;

public sealed class Icom7100ReceiveAudioProbeCliTests
{
    [Fact]
    public async Task AutomatedProbeReportsConfigurationAndRestore()
    {
        StringWriter output = new();
        AudioDeviceInfo input = new(
            "private-device-id",
            "USB Audio CODEC",
            AudioDeviceFlow.Input,
            isDefault: true);
        FakeRunner runner = new();

        int exitCode = await CliApplication.RunAsync(
            [
                "radio", "receive-audio-probe", "ic7100",
                "--port", "COM999",
                "--input", "1",
                "--seconds", "5"
            ],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery([input]),
            probeRunner: null,
            audioProbeRunner: null,
            receiveAudioProbeRunner: runner);

        string text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Equal("COM999", runner.PortName);
        Assert.Same(input, runner.Device);
        Assert.Equal(TimeSpan.FromSeconds(5), runner.Duration);
        Assert.Null(runner.RequestedFrequency);
        Assert.Null(runner.RequestedMode);
        Assert.Contains("144.050000 MHz", text, StringComparison.Ordinal);
        Assert.Contains("were restored", text, StringComparison.Ordinal);
        Assert.DoesNotContain("private-device-id", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExplicitFrequencyAndModeArePassedToProbe()
    {
        StringWriter output = new();
        AudioDeviceInfo input = new(
            "private-device-id",
            "Synthetic USB audio input",
            AudioDeviceFlow.Input,
            isDefault: true);
        FakeRunner runner = new();

        int exitCode = await CliApplication.RunAsync(
            [
                "radio", "receive-audio-probe", "ic7100",
                "--port", "COM999",
                "--input", "1",
                "--frequency-hz", "145500000",
                "--mode", "FM",
                "--seconds", "600"
            ],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery([input]),
            probeRunner: null,
            audioProbeRunner: null,
            receiveAudioProbeRunner: runner);

        Assert.Equal(0, exitCode);
        Assert.Equal(145_500_000, runner.RequestedFrequency?.Hertz);
        Assert.Equal(RadioMode.Fm, runner.RequestedMode);
        Assert.Equal(TimeSpan.FromSeconds(600), runner.Duration);
        Assert.Contains("145.500000 MHz, Fm", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Observation completed", output.ToString(), StringComparison.Ordinal);
    }

    private sealed class FakeRunner : IIcom7100ReceiveAudioProbeRunner
    {
        public string? PortName { get; private set; }

        public AudioDeviceInfo? Device { get; private set; }

        public TimeSpan Duration { get; private set; }

        public RadioFrequency? RequestedFrequency { get; private set; }

        public RadioMode? RequestedMode { get; private set; }

        public Task<Icom7100ReceiveAudioProbeExecution> RunAsync(
            string portName,
            int baudRate,
            AudioDeviceInfo device,
            TimeSpan duration,
            string outputDirectory,
            RadioFrequency? requestedFrequency = null,
            RadioMode? requestedMode = null,
            CancellationToken cancellationToken = default)
        {
            PortName = portName;
            Device = device;
            Duration = duration;
            RequestedFrequency = requestedFrequency;
            RequestedMode = requestedMode;
            Icom7100ReceiveState initial = new(
                new RadioFrequency(144_174_000),
                new Icom7100ModeSetting(RadioMode.Usb, 0x01, 1),
                SquelchLevel: 128);
            Icom7100ReceiveState configured = new(
                requestedFrequency ?? new RadioFrequency(144_050_000),
                requestedMode == RadioMode.Fm
                    ? new Icom7100ModeSetting(RadioMode.Fm, 0x05, 1)
                    : new Icom7100ModeSetting(RadioMode.Cw, 0x03, 1),
                SquelchLevel: 0);
            WasapiInputProbeResult result = new(
                48_000,
                2,
                16,
                AudioSampleEncoding.PcmInteger,
                duration,
                960_000,
                new AudioSignalSnapshot(480_000, 0.5f, 0.1, 0));
            AudioInputProbeExecution audio = new(
                true,
                "private-audio.log",
                "private-audio.wav",
                result,
                ToneAnalysis: null,
                Error: null);
            return Task.FromResult(
                new Icom7100ReceiveAudioProbeExecution(
                    true,
                    "private-cat.log",
                    audio,
                    initial,
                    configured,
                    ScanPoints: [],
                    ScanWaveFilePath: null,
                    RestoreSucceeded: true,
                    Error: null,
                    RestoreError: null));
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
