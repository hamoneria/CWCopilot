using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.UnitTests;

public sealed class Icom7100CwControllerTests
{
    [Fact]
    public async Task ReadsConfiguresSendsStopsAndRestoresCwState()
    {
        FakeCivTransport transport = new(
        [
            FrequencyResponse(14_174_000),
            new CivFrame(0xE0, 0x88, 0x04, [0x01, 0x02]),
            new CivFrame(0xE0, 0x88, 0x16, [0x47, 0x00]),
            new CivFrame(0xE0, 0x88, 0x14, [0x0C, 0x01, 0x28]),
            new CivFrame(0xE0, 0x88, 0x14, [0x0A, 0x00, 0x25]),
            Ack(), Ack(), Ack(), Ack(), TransceiverStatus(isTransmitting: true),
            Ack(), Ack(), Ack(), Ack()
        ]);
        Icom7100CwController controller = new(transport);

        Icom7100CwState initial = await controller.ReadStateAsync();
        await controller.SetModeAsync(Icom7100Protocol.EncodeMode(RadioMode.Cw), filter: 1);
        await controller.SetBreakInModeAsync(Icom7100BreakInMode.Semi);
        await controller.SetKeySpeedAsync(20);
        await controller.SendMessageAsync("CQ XX0TEST");
        Assert.True(await controller.ReadIsTransmittingAsync());
        await controller.StopAsync();
        await controller.SetKeySpeedLevelAsync(initial.KeySpeedLevel);
        await controller.SetBreakInModeAsync(initial.BreakInMode);
        await controller.SetModeAsync(initial.Mode.ModeCode, initial.Mode.Filter);

        Assert.Equal(RadioMode.Usb, initial.Mode.Mode);
        Assert.Equal(Icom7100BreakInMode.Off, initial.BreakInMode);
        Assert.Equal(128, initial.KeySpeedLevel);
        Assert.Equal(25, initial.RfPowerLevel);
        Assert.Equal(
            [0x03, 0x04, 0x16, 0x14, 0x14, 0x06, 0x16, 0x14, 0x17, 0x1C, 0x17, 0x14, 0x16, 0x06],
            transport.Requests.Select(static request => request.Command));
        Assert.Equal([0xFF], transport.Requests[10].Data.ToArray());
    }

    private static CivFrame Ack() => new(0xE0, 0x88, 0xFB);

    private static CivFrame TransceiverStatus(bool isTransmitting) =>
        new(0xE0, 0x88, 0x1C, [0x00, isTransmitting ? (byte)0x01 : (byte)0x00]);

    private static CivFrame FrequencyResponse(long frequency)
    {
        CivFrame request = Icom7100Civ.CreateSetFrequencyFrame(new RadioFrequency(frequency));
        return new CivFrame(0xE0, 0x88, 0x03, request.Data.Span);
    }

    private sealed class FakeCivTransport(IReadOnlyList<CivFrame> responses) : ICivTransport
    {
        private readonly Queue<CivFrame> _responses = new(responses);

        public List<CivFrame> Requests { get; } = [];

        public ValueTask OpenAsync(CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public Task<CivFrame> ExchangeAsync(
            CivFrame request,
            Func<CivFrame, bool> responsePredicate,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            CivFrame response = _responses.Dequeue();
            Assert.True(responsePredicate(response));
            return Task.FromResult(response);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
