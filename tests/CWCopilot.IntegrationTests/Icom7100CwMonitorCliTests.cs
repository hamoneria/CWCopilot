using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Discovery;
using CWCopilot.Audio.Signal;
using CWCopilot.Cli;
using CWCopilot.Cli.Diagnostics;
using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Discovery;
using CWCopilot.Radio.Icom;

namespace CWCopilot.IntegrationTests;

public sealed class Icom7100CwMonitorCliTests
{
    [Fact]
    public async Task MonitorPassesRadioConfigurationAndPrintsLiveMessage()
    {
        AudioDeviceInfo input = new(
            "synthetic-private-device-id",
            "Synthetic USB audio input",
            AudioDeviceFlow.Input,
            isDefault: true);
        FakeRunner runner = new();
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            [
                "radio", "monitor", "ic7100",
                "--port", "COM999",
                "--input", "1",
                "--frequency-hz", "145500000",
                "--mode", "FM",
                "--seconds", "20"
            ],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery([input]),
            icom7100CwMonitorRunner: runner);

        string text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Equal("COM999", runner.PortName);
        Assert.Equal(145_500_000, runner.Frequency.Hertz);
        Assert.Equal(RadioMode.Fm, runner.Mode);
        Assert.Contains("XX0TEST", text, StringComparison.Ordinal);
        Assert.Contains("were restored", text, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-private-device-id", text, StringComparison.Ordinal);
    }

    private sealed class FakeRunner : IIcom7100CwMonitorRunner
    {
        public string? PortName { get; private set; }

        public RadioFrequency Frequency { get; private set; }

        public RadioMode Mode { get; private set; }

        public async Task<Icom7100CwMonitorExecution> RunAsync(
            string portName,
            int baudRate,
            AudioDeviceInfo device,
            TimeSpan duration,
            string outputDirectory,
            RadioFrequency frequency,
            RadioMode mode,
            Func<CwAudioDecodeResult, ValueTask>? onMessage = null,
            CancellationToken cancellationToken = default)
        {
            PortName = portName;
            Frequency = frequency;
            Mode = mode;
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

            Icom7100ReceiveState initial = new(
                new RadioFrequency(145_000_000),
                new Icom7100ModeSetting(RadioMode.Usb, 0x01, 2),
                20);
            Icom7100ReceiveState configured = new(
                frequency,
                new Icom7100ModeSetting(mode, 0x05, 1),
                0);
            AudioCwMonitorExecution audio = new(
                true,
                "synthetic-audio-monitor.log",
                [message],
                Error: null);
            return new Icom7100CwMonitorExecution(
                true,
                "synthetic-cat-monitor.log",
                audio,
                initial,
                configured,
                RestoreSucceeded: true,
                Error: null,
                RestoreError: null);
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
