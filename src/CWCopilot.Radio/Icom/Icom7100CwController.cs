using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Radio.Icom;

public sealed class Icom7100CwController(ICivTransport transport)
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan IndicatorTimeout = TimeSpan.FromMilliseconds(250);

    public async Task<Icom7100SplitMode> ReadSplitModeAsync(CancellationToken cancellationToken)
    {
        CivFrame? reply = await ReadIndicatorAsync(Icom7100Civ.CreateReadSplitFrame(), cancellationToken)
            .ConfigureAwait(false);
        return reply is null ? Icom7100SplitMode.Unknown : Icom7100Protocol.DecodeSplitMode(reply);
    }

    internal async Task<int?> ReadMeterAsync(bool swr, CancellationToken cancellationToken)
    {
        CivFrame? reply = await ReadIndicatorAsync(
            swr ? Icom7100Civ.CreateReadSwrMeterFrame() : Icom7100Civ.CreateReadPowerMeterFrame(),
            cancellationToken).ConfigureAwait(false);
        if (reply is null) return null;
        try { return swr ? Icom7100Protocol.DecodeSwrMeter(reply) : Icom7100Protocol.DecodePowerMeter(reply); }
        catch (FormatException) { return null; }
    }

    private async Task<CivFrame?> ReadIndicatorAsync(CivFrame request, CancellationToken token)
    {
        try
        {
            CivFrame? reply = await transport.TryReadIndicatorAsync(request,
                frame => IsExpectedResponse(frame, 0xFA) || (request.Data.IsEmpty
                    ? IsExpectedResponse(frame, request.Command)
                    : IsExpectedDataResponse(frame, request.Command, request.Data.Span[0])),
                IndicatorTimeout, token).ConfigureAwait(false);
            return reply?.Command == 0xFA ? null : reply;
        }
        catch (TimeoutException) { return null; }
    }

    public async Task<Icom7100CwState> ReadStateAsync(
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
        CivFrame breakInResponse = await transport.ExchangeAsync(
                Icom7100Civ.CreateReadBreakInModeFrame(),
                static frame => IsExpectedDataResponse(frame, command: 0x16, subcommand: 0x47),
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        CivFrame keySpeedResponse = await transport.ExchangeAsync(
                Icom7100Civ.CreateReadKeySpeedFrame(),
                static frame => IsExpectedDataResponse(frame, command: 0x14, subcommand: 0x0C),
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        CivFrame rfPowerResponse = await transport.ExchangeAsync(
                Icom7100Civ.CreateReadRfPowerLevelFrame(),
                static frame => IsExpectedDataResponse(frame, command: 0x14, subcommand: 0x0A),
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);

        return new Icom7100CwState(
            Icom7100Protocol.DecodeFrequency(frequencyResponse),
            Icom7100Protocol.DecodeModeSetting(modeResponse),
            Icom7100Protocol.DecodeBreakInMode(breakInResponse),
            Icom7100Protocol.DecodeKeySpeedLevel(keySpeedResponse),
            Icom7100Protocol.DecodeRfPowerLevel(rfPowerResponse));
    }

    public Task SetFrequencyAsync(
        CWCopilot.Domain.Radio.RadioFrequency frequency,
        CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(
            Icom7100Civ.CreateSetFrequencyFrame(frequency),
            "frequency",
            cancellationToken);

    public Task SetModeAsync(
        byte modeCode,
        byte filter,
        CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(
            Icom7100Civ.CreateSetModeFrame(modeCode, filter),
            "mode",
            cancellationToken);

    public Task SetBreakInModeAsync(
        Icom7100BreakInMode mode,
        CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(
            Icom7100Civ.CreateSetBreakInModeFrame(mode),
            "break-in mode",
            cancellationToken);

    public Task SetKeySpeedAsync(
        int wordsPerMinute,
        CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(
            Icom7100Civ.CreateSetKeySpeedFrame(wordsPerMinute),
            "key speed",
            cancellationToken);

    public Task SetKeySpeedLevelAsync(
        int level,
        CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(
            Icom7100Civ.CreateSetKeySpeedLevelFrame(level),
            "key speed",
            cancellationToken);

    public Task SetRfPowerLevelAsync(
        int level,
        CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(
            Icom7100Civ.CreateSetRfPowerLevelFrame(level),
            "RF power",
            cancellationToken);

    public Task SendMessageAsync(
        string message,
        CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(
            Icom7100Civ.CreateSendCwMessageFrame(message),
            "CW message",
            cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken = default) =>
        SendAcknowledgedAsync(
            Icom7100Civ.CreateStopCwMessageFrame(),
            "CW stop",
            cancellationToken);

    public async Task<bool> ReadIsTransmittingAsync(
        CancellationToken cancellationToken = default)
    {
        CivFrame response = await transport.ExchangeAsync(
                Icom7100Civ.CreateReadTransceiverStatusFrame(),
                static frame => IsExpectedDataResponse(
                    frame,
                    command: 0x1C,
                    subcommand: 0x00),
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        return Icom7100Protocol.DecodeIsTransmitting(response);
    }

    private async Task SendAcknowledgedAsync(
        CivFrame request,
        string operation,
        CancellationToken cancellationToken)
    {
        CivFrame response = await transport.ExchangeAsync(
                request,
                IsAckOrNak,
                CommandTimeout,
                cancellationToken)
            .ConfigureAwait(false);
        if (response.Command != 0xFB)
        {
            throw new InvalidOperationException($"IC-7100 rejected CI-V {operation} update.");
        }
    }

    private static bool IsExpectedResponse(CivFrame frame, byte command) =>
        frame.DestinationAddress == Icom7100Civ.DefaultControllerAddress &&
        frame.SourceAddress == Icom7100Civ.DefaultRadioAddress &&
        frame.Command == command;

    private static bool IsExpectedDataResponse(CivFrame frame, byte command, byte subcommand) =>
        IsExpectedResponse(frame, command) &&
        frame.Data.Length >= 1 &&
        frame.Data.Span[0] == subcommand;

    private static bool IsAckOrNak(CivFrame frame) =>
        IsExpectedResponse(frame, command: 0xFA) ||
        IsExpectedResponse(frame, command: 0xFB);
}
