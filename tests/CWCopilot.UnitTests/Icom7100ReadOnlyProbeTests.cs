using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.UnitTests;

public sealed class Icom7100ReadOnlyProbeTests
{
    [Fact]
    public async Task ProbeSendsOnlyReadFrequencyAndReadModeCommands()
    {
        FakeCivTransport transport = new(
        [
            new CivFrame(0xE0, 0x88, 0x03, [0x00, 0x00, 0x06, 0x14, 0x00]),
            new CivFrame(0xE0, 0x88, 0x04, [0x03, 0x01])
        ]);
        Icom7100ReadOnlyProbe probe = new(transport);

        Icom7100ProbeResult result = await probe.RunAsync();

        Assert.Equal([0x03, 0x04], transport.Commands);
        Assert.Equal(14_060_000, result.Frequency.Hertz);
        Assert.Equal(RadioMode.Cw, result.Mode);
    }

    private sealed class FakeCivTransport(IReadOnlyList<CivFrame> responses) : ICivTransport
    {
        private readonly Queue<CivFrame> _responses = new(responses);
        private readonly List<byte> _commands = [];

        public IReadOnlyList<byte> Commands => _commands;

        public ValueTask OpenAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }

        public Task<CivFrame> ExchangeAsync(
            CivFrame request,
            Func<CivFrame, bool> responsePredicate,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _commands.Add(request.Command);
            CivFrame response = _responses.Dequeue();
            Assert.True(responsePredicate(response));
            return Task.FromResult(response);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
