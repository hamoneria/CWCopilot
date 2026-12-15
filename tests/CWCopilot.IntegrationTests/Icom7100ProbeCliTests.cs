using CWCopilot.Audio.Discovery;
using CWCopilot.Cli;
using CWCopilot.Cli.Diagnostics;
using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Discovery;
using CWCopilot.Radio.Icom;

namespace CWCopilot.IntegrationTests;

public sealed class Icom7100ProbeCliTests
{
    [Fact]
    public async Task ProbePrintsReadOnlyResultAndLogPath()
    {
        StringWriter output = new();
        FakeProbeRunner runner = new();

        int exitCode = await CliApplication.RunAsync(
            ["radio", "probe", "ic7100", "--port", "COM999"],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery(),
            runner);

        string text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Equal("COM999", runner.PortName);
        Assert.Equal(19_200, runner.BaudRate);
        Assert.Contains("PTT/TX is unavailable", text, StringComparison.Ordinal);
        Assert.Contains("14.060000 MHz", text, StringComparison.Ordinal);
        Assert.Contains("synthetic-probe.log", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProbeRequiresExplicitComPort()
    {
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            ["radio", "probe", "ic7100"],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery(),
            new FakeProbeRunner());

        Assert.Equal(2, exitCode);
        Assert.Contains(
            "specify a COM port explicitly",
            output.ToString(),
            StringComparison.Ordinal);
    }

    private sealed class FakeProbeRunner : IIcom7100ProbeRunner
    {
        public string? PortName { get; private set; }

        public int BaudRate { get; private set; }

        public Task<Icom7100ProbeExecution> RunAsync(
            string portName,
            int baudRate,
            string outputDirectory,
            CancellationToken cancellationToken = default)
        {
            PortName = portName;
            BaudRate = baudRate;
            Icom7100ProbeResult result = new(new RadioFrequency(14_060_000), RadioMode.Cw);
            return Task.FromResult(
                new Icom7100ProbeExecution(
                    true,
                    "synthetic-probe.log",
                    result,
                    Error: null));
        }
    }

    private sealed class FakeSerialPortDiscovery : ISerialPortDiscovery
    {
        public IReadOnlyList<SerialPortDevice> Discover() => [];
    }

    private sealed class FakeAudioDeviceDiscovery : IAudioDeviceDiscovery
    {
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() => [];
    }
}
