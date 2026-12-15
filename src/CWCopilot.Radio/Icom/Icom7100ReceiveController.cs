using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Radio.Icom;

public sealed class Icom7100ReceiveController(ICivTransport transport)
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(2);

    public async Task<Icom7100ReceiveState> ReadStateAsync(
        CancellationToken cancellationToken = default)
    {
        CivFrame frequencyResponse = await transport.ExchangeAsync(
                Icom7100Civ.CreateReadFrequencyFrame(),
                static frame => IsExpectedResponse(frame, command: 0x03),
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        CivFrame modeResponse = await transport.ExchangeAsync(
                Icom7100Civ.CreateReadModeFrame(),
                static frame => IsExpectedResponse(frame, command: 0x04),
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        CivFrame squelchResponse = await transport.ExchangeAsync(
                Icom7100Civ.CreateReadSquelchLevelFrame(),
                static frame => IsExpectedLevelResponse(frame, subcommand: 0x03),
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);

        return new Icom7100ReceiveState(
            Icom7100Protocol.DecodeFrequency(frequencyResponse),
            Icom7100Protocol.DecodeModeSetting(modeResponse),
            Icom7100Protocol.DecodeSquelchLevel(squelchResponse));
    }

    public async Task SetFrequencyAsync(
        RadioFrequency frequency,
        CancellationToken cancellationToken = default)
    {
        CivFrame response = await transport.ExchangeAsync(
                Icom7100Civ.CreateSetFrequencyFrame(frequency),
                IsAckOrNak,
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        EnsureAcknowledged(response, "frequency");
    }

    public Task SetModeAsync(
        RadioMode mode,
        byte filter = 1,
        CancellationToken cancellationToken = default) =>
        SetModeAsync(Icom7100Protocol.EncodeMode(mode), filter, cancellationToken);

    public async Task SetModeAsync(
        byte modeCode,
        byte filter,
        CancellationToken cancellationToken = default)
    {
        CivFrame response = await transport.ExchangeAsync(
                Icom7100Civ.CreateSetModeFrame(modeCode, filter),
                IsAckOrNak,
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        EnsureAcknowledged(response, "mode");
    }

    public async Task SetSquelchLevelAsync(
        int level,
        CancellationToken cancellationToken = default)
    {
        CivFrame response = await transport.ExchangeAsync(
                Icom7100Civ.CreateSetSquelchLevelFrame(level),
                IsAckOrNak,
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        EnsureAcknowledged(response, "squelch level");
    }

    private static bool IsExpectedResponse(CivFrame frame, byte command) =>
        frame.DestinationAddress == Icom7100Civ.DefaultControllerAddress &&
        frame.SourceAddress == Icom7100Civ.DefaultRadioAddress &&
        frame.Command == command;

    private static bool IsAckOrNak(CivFrame frame) =>
        frame.DestinationAddress == Icom7100Civ.DefaultControllerAddress &&
        frame.SourceAddress == Icom7100Civ.DefaultRadioAddress &&
        frame.Command is 0xFA or 0xFB;

    private static bool IsExpectedLevelResponse(CivFrame frame, byte subcommand) =>
        IsExpectedResponse(frame, command: 0x14) &&
        frame.Data.Length >= 1 &&
        frame.Data.Span[0] == subcommand;

    private static void EnsureAcknowledged(CivFrame response, string operation)
    {
        if (response.Command != 0xFB)
        {
            throw new InvalidOperationException($"IC-7100 rejected CI-V {operation} update.");
        }
    }
}
