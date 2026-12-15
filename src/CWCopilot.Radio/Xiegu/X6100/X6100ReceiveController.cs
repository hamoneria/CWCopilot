using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Radio.Xiegu.X6100;

public sealed class X6100ReceiveController(ICivTransport transport)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public async Task VerifyIdentityAsync(CancellationToken cancellationToken = default)
    {
        CivFrame response = await transport.ExchangeAsync(
                X6100Civ.ReadTransceiverId(),
                static frame => IsResponse(frame, 0x1D),
                Timeout,
                cancellationToken)
            .ConfigureAwait(false);
        if (!X6100Protocol.IsX6100Identity(response))
        {
            throw new InvalidOperationException(
                "The CAT device did not identify itself as a Xiegu X6100.");
        }
    }

    public async Task<X6100ReceiveState> ReadStateAsync(
        CancellationToken cancellationToken = default)
    {
        CivFrame frequency = await ExchangeAsync(X6100Civ.ReadFrequency(), 0x03, cancellationToken)
            .ConfigureAwait(false);
        CivFrame mode = await ExchangeAsync(X6100Civ.ReadMode(), 0x04, cancellationToken)
            .ConfigureAwait(false);
        CivFrame squelch = await transport.ExchangeAsync(
                X6100Civ.ReadSquelch(),
                static frame => IsResponse(frame, 0x14) &&
                    frame.Data.Length > 0 && frame.Data.Span[0] == 0x03,
                Timeout,
                cancellationToken)
            .ConfigureAwait(false);
        (RadioMode decodedMode, byte code, byte filter) = X6100Protocol.DecodeMode(mode);
        return new X6100ReceiveState(
            X6100Protocol.DecodeFrequency(frequency),
            decodedMode,
            code,
            filter,
            X6100Protocol.DecodeSquelch(squelch));
    }

    public Task SetFrequencyAsync(
        RadioFrequency frequency,
        CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(X6100Civ.SetFrequency(frequency), cancellationToken);

    public Task SetModeAsync(
        RadioMode mode,
        byte filter,
        CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(X6100Civ.SetMode(mode, filter), cancellationToken);

    public Task SetSquelchAsync(
        int level,
        CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(X6100Civ.SetSquelch(level), cancellationToken);

    public async Task<bool> ReadIsTransmittingAsync(
        CancellationToken cancellationToken = default)
    {
        CivFrame response = await ExchangeAsync(
                X6100Civ.ReadTransmitState(),
                0x1C,
                cancellationToken)
            .ConfigureAwait(false);
        return X6100Protocol.DecodeTransmitState(response);
    }

    private async Task<CivFrame> ExchangeAsync(
        CivFrame request,
        byte command,
        CancellationToken cancellationToken) =>
        await transport.ExchangeAsync(
                request,
                frame => IsResponse(frame, command),
                Timeout,
                cancellationToken)
            .ConfigureAwait(false);

    private async Task SendAcknowledgedAsync(
        CivFrame request,
        CancellationToken cancellationToken)
    {
        CivFrame response = await transport.ExchangeAsync(
                request,
                static frame => IsResponse(frame, 0xFA) || IsResponse(frame, 0xFB),
                Timeout,
                cancellationToken)
            .ConfigureAwait(false);
        if (response.Command != 0xFB)
        {
            throw new InvalidOperationException("X6100 rejected the CI-V update.");
        }
    }

    private static bool IsResponse(CivFrame frame, byte command) =>
        frame.DestinationAddress == X6100Civ.DefaultControllerAddress &&
        frame.SourceAddress == X6100Civ.DefaultRadioAddress &&
        frame.Command == command;
}
