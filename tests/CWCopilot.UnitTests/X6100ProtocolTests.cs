using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom.Civ;
using CWCopilot.Radio.Xiegu.X6100;

namespace CWCopilot.UnitTests;

public sealed class X6100ProtocolTests
{
    [Fact]
    public void UsesDocumentedAddressAndEncodesFrequency()
    {
        CivFrame frame = X6100Civ.SetFrequency(new RadioFrequency(14_050_000));

        Assert.Equal(0xA4, frame.DestinationAddress);
        Assert.Equal(0xE0, frame.SourceAddress);
        Assert.Equal(0x05, frame.Command);
        Assert.Equal([0x00, 0x00, 0x05, 0x14, 0x00], frame.Data.ToArray());
    }

    [Fact]
    public void DecodesFrequencyModeSquelchAndIdentity()
    {
        RadioFrequency frequency = X6100Protocol.DecodeFrequency(
            new CivFrame(0xE0, 0xA4, 0x03, [0x00, 0x00, 0x05, 0x14, 0x00]));
        (RadioMode mode, byte code, byte filter) = X6100Protocol.DecodeMode(
            new CivFrame(0xE0, 0xA4, 0x04, [0x03, 0x02]));
        int squelch = X6100Protocol.DecodeSquelch(
            new CivFrame(0xE0, 0xA4, 0x14, [0x03, 0x01, 0x28]));
        bool identity = X6100Protocol.IsX6100Identity(
            new CivFrame(0xE0, 0xA4, 0x1D, [0x19, 0x61, 0x00]));

        Assert.Equal(14_050_000, frequency.Hertz);
        Assert.Equal(RadioMode.Cw, mode);
        Assert.Equal(0x03, code);
        Assert.Equal(2, filter);
        Assert.Equal(128, squelch);
        Assert.True(identity);
    }

    [Fact]
    public async Task ControllerVerifiesIdentityBeforeUse()
    {
        FakeTransport transport = new(
        [
            new CivFrame(0xE0, 0xA4, 0x1D, [0x19, 0x61, 0x00])
        ]);
        X6100ReceiveController controller = new(transport);

        await controller.VerifyIdentityAsync();

        Assert.Equal(0x1D, Assert.Single(transport.Requests).Command);
    }

    [Theory]
    [InlineData(500_000)]
    [InlineData(30_000_000)]
    [InlineData(50_000_000)]
    [InlineData(54_000_000)]
    public void AcceptsDocumentedReceiveRangeBoundaries(long frequencyHz)
    {
        CivFrame frame = X6100Civ.SetFrequency(new RadioFrequency(frequencyHz));

        Assert.Equal(0x05, frame.Command);
    }

    [Theory]
    [InlineData(499_999)]
    [InlineData(30_000_001)]
    [InlineData(49_999_999)]
    [InlineData(54_000_001)]
    [InlineData(144_050_000)]
    [InlineData(430_050_000)]
    public void RejectsFrequencyOutsideDocumentedReceiveRanges(long frequencyHz)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            X6100Civ.SetFrequency(new RadioFrequency(frequencyHz)));
    }

    [Fact]
    public void RejectsUnsupportedDataModeBeforeCreatingCatFrame()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            X6100Civ.SetMode(RadioMode.Data, filter: 1));
    }

    private sealed class FakeTransport(IReadOnlyList<CivFrame> responses) : ICivTransport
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
            Requests.Add(request);
            CivFrame response = _responses.Dequeue();
            Assert.True(responsePredicate(response));
            return Task.FromResult(response);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
