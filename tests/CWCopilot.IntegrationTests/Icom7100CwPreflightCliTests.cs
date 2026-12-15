using CWCopilot.Audio.Discovery;
using CWCopilot.Cli;
using CWCopilot.Cli.Diagnostics;
using CWCopilot.Radio.Discovery;
using CWCopilot.Radio.Icom;

namespace CWCopilot.IntegrationTests;

public sealed class Icom7100CwPreflightCliTests
{
    [Fact]
    public async Task ReportsReadOnlyCwState()
    {
        StringWriter output = new();
        FakeRunner runner = new();

        int exitCode = await CliApplication.RunAsync(
            ["radio", "cw-preflight", "ic7100", "--port", "COM999"],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery(),
            icom7100CwPreflightRunner: runner);

        string text = output.ToString();
        Assert.Equal(0, exitCode);
        Assert.Equal("COM999", runner.PortName);
        Assert.Contains(
            "command 17, PTT, and TX are unavailable",
            text,
            StringComparison.Ordinal);
        Assert.Contains("Preflight PASS", text, StringComparison.Ordinal);
        Assert.Contains(
            "radio settings were not changed",
            text,
            StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeRunner : IIcom7100CwPreflightRunner
    {
        public string? PortName { get; private set; }

        public Task<Icom7100CwPreflightExecution> RunAsync(
            string portName,
            int baudRate,
            string outputDirectory,
            CancellationToken cancellationToken = default)
        {
            PortName = portName;
            Icom7100CwState state = new(
                new CWCopilot.Domain.Radio.RadioFrequency(14_060_000),
                new Icom7100ModeSetting(
                    CWCopilot.Domain.Radio.RadioMode.Cw,
                    ModeCode: 0x03,
                    Filter: 1),
                Icom7100BreakInMode.Off,
                KeySpeedLevel: 128,
                RfPowerLevel: 25);
            return Task.FromResult(
                new Icom7100CwPreflightExecution(
                    true,
                    "synthetic-preflight.log",
                    state,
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
