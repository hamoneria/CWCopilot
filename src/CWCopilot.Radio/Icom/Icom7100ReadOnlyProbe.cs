using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Radio.Icom;

public sealed class Icom7100ReadOnlyProbe(ICivTransport transport)
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(2);

    public async Task<Icom7100ProbeResult> RunAsync(
        CancellationToken cancellationToken = default)
    {
        await transport.OpenAsync(cancellationToken).ConfigureAwait(false);

        CivFrame frequencyResponse = await transport.ExchangeAsync(
                Icom7100Civ.CreateReadFrequencyFrame(),
                static frame => IsExpectedResponse(frame, command: 0x03),
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        RadioFrequency frequency = Icom7100Protocol.DecodeFrequency(frequencyResponse);

        CivFrame modeResponse = await transport.ExchangeAsync(
                Icom7100Civ.CreateReadModeFrame(),
                static frame => IsExpectedResponse(frame, command: 0x04),
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        RadioMode mode = Icom7100Protocol.DecodeMode(modeResponse);

        return new Icom7100ProbeResult(frequency, mode);
    }

    private static bool IsExpectedResponse(CivFrame frame, byte command) =>
        frame.DestinationAddress == Icom7100Civ.DefaultControllerAddress &&
        frame.SourceAddress == Icom7100Civ.DefaultRadioAddress &&
        frame.Command == command;
}
