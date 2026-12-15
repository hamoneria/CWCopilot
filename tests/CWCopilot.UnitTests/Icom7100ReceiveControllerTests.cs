using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.UnitTests;

public sealed class Icom7100ReceiveControllerTests
{
    [Fact]
    public async Task ConfiguresCwReceiveAndCanRestoreOriginalState()
    {
        FakeCivTransport transport = new(
        [
            FrequencyResponse(144_174_000),
            new CivFrame(0xE0, 0x88, 0x04, [0x01, 0x02]),
            new CivFrame(0xE0, 0x88, 0x14, [0x03, 0x01, 0x28]),
            Acknowledgement(),
            Acknowledgement(),
            Acknowledgement(),
            Acknowledgement(),
            Acknowledgement(),
            Acknowledgement(),
        ]);
        Icom7100ReceiveController controller = new(transport);

        Icom7100ReceiveState initial = await controller.ReadStateAsync();
        await controller.SetFrequencyAsync(new RadioFrequency(144_050_000));
        await controller.SetModeAsync(RadioMode.Cw, filter: 1);
        await controller.SetSquelchLevelAsync(0);
        await controller.SetFrequencyAsync(initial.Frequency);
        await controller.SetModeAsync(initial.Mode.ModeCode, initial.Mode.Filter);
        await controller.SetSquelchLevelAsync(initial.SquelchLevel);

        Assert.Equal(144_174_000, initial.Frequency.Hertz);
        Assert.Equal(RadioMode.Usb, initial.Mode.Mode);
        Assert.Equal(2, initial.Mode.Filter);
        Assert.Equal(128, initial.SquelchLevel);
        Assert.Equal([0x03, 0x04, 0x14, 0x05, 0x06, 0x14, 0x05, 0x06, 0x14], transport.Commands);
        Assert.Equal([0x03, 0x01], transport.Requests[4].Data.ToArray());
        Assert.Equal([0x03, 0x00, 0x00], transport.Requests[5].Data.ToArray());
        Assert.Equal([0x01, 0x02], transport.Requests[7].Data.ToArray());
        Assert.Equal([0x03, 0x01, 0x28], transport.Requests[8].Data.ToArray());
    }

    [Fact]
    public async Task RejectsNegativeAcknowledgement()
    {
        FakeCivTransport transport = new([new CivFrame(0xE0, 0x88, 0xFA)]);
        Icom7100ReceiveController controller = new(transport);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.SetModeAsync(RadioMode.Cw));

        Assert.Contains("rejected", exception.Message, StringComparison.Ordinal);
    }

    private static CivFrame Acknowledgement() => new(0xE0, 0x88, 0xFB);

    private static CivFrame FrequencyResponse(long frequency)
    {
        CivFrame request = Icom7100Civ.CreateSetFrequencyFrame(new RadioFrequency(frequency));
        return new CivFrame(0xE0, 0x88, 0x03, request.Data.Span);
    }

    private sealed class FakeCivTransport(IReadOnlyList<CivFrame> responses) : ICivTransport
    {
        private readonly Queue<CivFrame> _responses = new(responses);
        private readonly List<CivFrame> _requests = [];

        public List<CivFrame> Requests => _requests;

        public IReadOnlyList<byte> Commands => _requests.Select(static request => request.Command).ToArray();

        public ValueTask OpenAsync(CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public Task<CivFrame> ExchangeAsync(
            CivFrame request,
            Func<CivFrame, bool> responsePredicate,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _requests.Add(request);
            CivFrame response = _responses.Dequeue();
            Assert.True(responsePredicate(response));
            return Task.FromResult(response);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
