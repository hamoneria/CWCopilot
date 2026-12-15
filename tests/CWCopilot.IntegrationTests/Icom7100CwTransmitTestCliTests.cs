using CWCopilot.Audio.Discovery;
using CWCopilot.Cli;
using CWCopilot.Cli.Diagnostics;
using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Discovery;
using CWCopilot.Radio.Icom;

namespace CWCopilot.IntegrationTests;

public sealed class Icom7100CwTransmitTestCliTests
{
    [Fact]
    public async Task RequiresExplicitAuthorizationBeforeCallingRunner()
    {
        FakeRunner runner = new();
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            [
                "radio", "transmit-test", "ic7100",
                "--port", "COM999",
                "--frequency-hz", "14060000",
                "--station-call", "XX0TEST"
            ],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery(),
            icom7100CwTransmitTestRunner: runner);

        Assert.Equal(2, exitCode);
        Assert.False(runner.WasCalled);
    }

    [Fact]
    public async Task AuthorizedSyntheticTestUsesFixedIdentifyingMessage()
    {
        FakeRunner runner = new();
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            [
                "radio", "transmit-test", "ic7100",
                "--port", "COM999",
                "--frequency-hz", "14060000",
                "--station-call", "XX0TEST",
                "--confirm", "RF_TX_AUTHORIZED"
            ],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery(),
            icom7100CwTransmitTestRunner: runner);

        Assert.Equal(0, exitCode);
        Assert.True(runner.WasCalled);
        Assert.Equal("VVV DE XX0TEST TEST", runner.Message);
        Assert.Equal(14_060_000, runner.Frequency?.Hertz);
        Assert.Contains("real RF transmission", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("were restored", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsFrequencyOutsideRecommendedCwSegment()
    {
        FakeRunner runner = new();
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            [
                "radio", "transmit-test", "ic7100",
                "--port", "COM999",
                "--frequency-hz", "144550000",
                "--station-call", "XX0TEST",
                "--confirm", "RF_TX_AUTHORIZED"
            ],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery(),
            icom7100CwTransmitTestRunner: runner);

        Assert.Equal(2, exitCode);
        Assert.False(runner.WasCalled);
        Assert.Contains("DENIED", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuthorizedManualSendPassesExactNormalizedTextToRunner()
    {
        FakeRunner runner = new();
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            [
                "radio", "send-cw", "ic7100",
                "--port", "COM999",
                "--frequency-hz", "14060000",
                "--station-call", "XX0TEST",
                "--text", "cq de xx0test",
                "--confirm", "CW_SEND_AUTHORIZED"
            ],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery(),
            icom7100CwTransmitTestRunner: runner);

        Assert.Equal(0, exitCode);
        Assert.True(runner.WasCalled);
        Assert.Equal("CQ DE XX0TEST", runner.Message);
        Assert.Contains("Manual CW transmission: PASS", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManualSendRejectsTextWithoutStationCallsign()
    {
        FakeRunner runner = new();
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            [
                "radio", "send-cw", "ic7100",
                "--port", "COM999",
                "--frequency-hz", "14060000",
                "--station-call", "XX0TEST",
                "--text", "CQ CQ CQ",
                "--confirm", "CW_SEND_AUTHORIZED"
            ],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery(),
            icom7100CwTransmitTestRunner: runner);

        Assert.Equal(2, exitCode);
        Assert.False(runner.WasCalled);
        Assert.Contains("callsign", output.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ManualSendRejectsMessageOverRadioLimitBeforeCallingRunner()
    {
        FakeRunner runner = new();
        StringWriter output = new();

        int exitCode = await CliApplication.RunAsync(
            [
                "radio", "send-cw", "ic7100",
                "--port", "COM999",
                "--frequency-hz", "14060000",
                "--station-call", "XX0TEST",
                "--text", "CQ CQ CQ DE XX0TEST XX0TEST TEST",
                "--confirm", "CW_SEND_AUTHORIZED"
            ],
            output,
            new FakeSerialPortDiscovery(),
            new FakeAudioDeviceDiscovery(),
            icom7100CwTransmitTestRunner: runner);

        Assert.Equal(2, exitCode);
        Assert.False(runner.WasCalled);
        Assert.Contains("30", output.ToString(), StringComparison.Ordinal);
    }

    private sealed class FakeRunner : IIcom7100CwTransmitTestRunner
    {
        public bool WasCalled { get; private set; }

        public RadioFrequency? Frequency { get; private set; }

        public string? Message { get; private set; }

        public Task<Icom7100CwTransmitTestExecution> RunAsync(
            string portName,
            int baudRate,
            RadioFrequency frequency,
            string message,
            int wordsPerMinute,
            string outputDirectory,
            CancellationToken cancellationToken = default)
        {
            WasCalled = true;
            Frequency = frequency;
            Message = message;
            Icom7100CwState state = new(
                new RadioFrequency(14_174_000),
                new Icom7100ModeSetting(RadioMode.Usb, ModeCode: 0x01, Filter: 2),
                Icom7100BreakInMode.Off,
                KeySpeedLevel: 85,
                RfPowerLevel: 25);
            return Task.FromResult(
                new Icom7100CwTransmitTestExecution(
                    true,
                    "synthetic-transmit-test.log",
                    state,
                    state,
                    state,
                    RestoreSucceeded: true,
                    WasCancelled: false,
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
