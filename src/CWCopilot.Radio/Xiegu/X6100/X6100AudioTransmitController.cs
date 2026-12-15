using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Radio.Xiegu.X6100;

public sealed record X6100AudioTransmitState(X6100ReceiveState Receive, int RfPowerLevel,
    bool DataMode, byte DataFilter, bool XitEnabled, bool VoxEnabled, bool CompressorEnabled);

/// <summary>Документированные команды X6100 для USB-аудио CW в режиме U-DIG.</summary>
public sealed class X6100AudioTransmitController(ICivTransport transport)
{
    public const int ToneFrequencyHz = 700;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private readonly X6100ReceiveController _receive = new(transport);

    public Task<bool> ReadIsTransmittingAsync(CancellationToken token) => _receive.ReadIsTransmittingAsync(token);

    public async Task<X6100AudioTransmitState> ReadStateAsync(CancellationToken token)
    {
        X6100ReceiveState receive = await _receive.ReadStateAsync(token).ConfigureAwait(false);
        CivFrame power = await ReadAsync(0x14, 0x0A, token).ConfigureAwait(false);
        ReadOnlyMemory<byte> data = (await ReadAsync(0x1A, 0x06, token).ConfigureAwait(false)).Data;
        if (data.Length != 3 || data.Span[1] > 1 || data.Span[2] is < 1 or > 3)
            throw new FormatException("Некорректный ответ режима данных X6100.");
        bool xit = await ReadSwitchAsync(0x21, 0x02, token).ConfigureAwait(false);
        bool vox = await ReadSwitchAsync(0x16, 0x46, token).ConfigureAwait(false);
        bool compressor = await ReadSwitchAsync(0x16, 0x44, token).ConfigureAwait(false);
        return new(receive, DecodeLevel(power.Data.Span), data.Span[1] != 0, data.Span[2], xit, vox, compressor);
    }

    public async Task ConfigureAsync(RadioFrequency carrier, int powerLevel, CancellationToken token)
    {
        if (powerLevel is < 0 or > 255) throw new ArgumentOutOfRangeException(nameof(powerLevel));
        RadioFrequency dial = DialFrequency(carrier);
        if (await ReadIsTransmittingAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("X6100 уже передаёт. Сначала выполните STOP.");
        // USB-CW — явно выбранная симплексная работа. X6100 не предоставляет
        // надёжного чтения SPLIT; включать его обратно по догадке нельзя.
        await WriteAsync(0x0F, [0x00], token).ConfigureAwait(false);
        await WriteAsync(0x21, [0x02, 0x00], token).ConfigureAwait(false);
        await WriteAsync(0x16, [0x46, 0x00], token).ConfigureAwait(false);
        await WriteAsync(0x16, [0x44, 0x00], token).ConfigureAwait(false);
        await _receive.SetModeAsync(RadioMode.Usb, 1, token).ConfigureAwait(false);
        await WriteAsync(0x1A, [0x06, 0x01, 0x01], token).ConfigureAwait(false);
        await _receive.SetFrequencyAsync(dial, token).ConfigureAwait(false);
        await SetPowerAsync(powerLevel, token).ConfigureAwait(false);
        X6100AudioTransmitState configured = await ReadStateAsync(token).ConfigureAwait(false);
        if (configured.Receive.Frequency != dial || configured.Receive.Mode != RadioMode.Usb ||
            !configured.DataMode || configured.DataFilter != 1 || configured.RfPowerLevel != powerLevel ||
            configured.XitEnabled || configured.VoxEnabled || configured.CompressorEnabled)
            throw new InvalidOperationException("X6100 не подтвердил параметры USB-CW. Передача отменена.");
    }

    public static RadioFrequency DialFrequency(RadioFrequency carrier)
    {
        RadioFrequency dial = new(carrier.Hertz - ToneFrequencyHz);
        X6100Capabilities.EnsureReceiveFrequencySupported(dial);
        return dial;
    }

    public Task SetTransmitAsync(bool enabled, CancellationToken token) =>
        WriteAsync(0x1C, [0x00, enabled ? (byte)1 : (byte)0], token);

    public async Task VerifyTransmitFrequencyAsync(RadioFrequency carrier, CancellationToken token)
    {
        if (!await ReadIsTransmittingAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("X6100 не подтвердил начало TX.");
        X6100ReceiveState actual = await _receive.ReadStateAsync(token).ConfigureAwait(false);
        if (actual.Frequency != DialFrequency(carrier) || actual.Mode != RadioMode.Usb)
            throw new InvalidOperationException("X6100 передаёт с неожиданными настройками; USB-аудио не запущено.");
    }

    public async Task RestoreAsync(X6100AudioTransmitState original, CancellationToken token)
    {
        if (await ReadIsTransmittingAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("Восстановление X6100 запрещено до подтверждённого RX.");
        await SetPowerAsync(original.RfPowerLevel, token).ConfigureAwait(false);
        await _receive.SetModeAsync(original.Receive.Mode, original.Receive.Filter, token).ConfigureAwait(false);
        await WriteAsync(0x1A, [0x06, original.DataMode ? (byte)1 : (byte)0, original.DataFilter], token).ConfigureAwait(false);
        await _receive.SetFrequencyAsync(original.Receive.Frequency, token).ConfigureAwait(false);
        await WriteAsync(0x21, [0x02, original.XitEnabled ? (byte)1 : (byte)0], token).ConfigureAwait(false);
        await WriteAsync(0x16, [0x46, original.VoxEnabled ? (byte)1 : (byte)0], token).ConfigureAwait(false);
        await WriteAsync(0x16, [0x44, original.CompressorEnabled ? (byte)1 : (byte)0], token).ConfigureAwait(false);
        if (await ReadStateAsync(token).ConfigureAwait(false) != original)
            throw new InvalidOperationException("X6100 не подтвердил восстановление настроек.");
    }

    private Task SetPowerAsync(int value, CancellationToken token) => WriteAsync(0x14,
        [0x0A, (byte)(value / 100), (byte)(((value % 100 / 10) << 4) | value % 10)], token);

    private static int DecodeLevel(ReadOnlySpan<byte> data)
    {
        if (data.Length != 3 || data[1] > 2 || (data[2] >> 4) > 9 || (data[2] & 15) > 9)
            throw new FormatException("Некорректный уровень мощности X6100.");
        int level = data[1] * 100 + (data[2] >> 4) * 10 + (data[2] & 15);
        return level <= 255 ? level : throw new FormatException("Некорректный уровень мощности X6100.");
    }

    private async Task<bool> ReadSwitchAsync(byte command, byte subcommand, CancellationToken token)
    {
        CivFrame frame = await ReadAsync(command, subcommand, token).ConfigureAwait(false);
        if (frame.Data.Length != 2 || frame.Data.Span[1] > 1)
            throw new FormatException("Некорректный ответ переключателя X6100.");
        return frame.Data.Span[1] != 0;
    }

    private Task<CivFrame> ReadAsync(byte command, byte subcommand, CancellationToken token) =>
        transport.ExchangeAsync(new(X6100Civ.DefaultRadioAddress, X6100Civ.DefaultControllerAddress, command, [subcommand]),
            frame => IsResponse(frame, command) && frame.Data.Length > 0 && frame.Data.Span[0] == subcommand,
            Timeout, token);

    private async Task WriteAsync(byte command, byte[] data, CancellationToken token)
    {
        CivFrame response = await transport.ExchangeAsync(
            new(X6100Civ.DefaultRadioAddress, X6100Civ.DefaultControllerAddress, command, data),
            frame => IsResponse(frame, 0xFB) || IsResponse(frame, 0xFA), Timeout, token).ConfigureAwait(false);
        if (response.Command != 0xFB) throw new InvalidOperationException("X6100 отклонил настройку USB-CW.");
    }

    private static bool IsResponse(CivFrame frame, byte command) => frame.Command == command &&
        frame.DestinationAddress == X6100Civ.DefaultControllerAddress && frame.SourceAddress == X6100Civ.DefaultRadioAddress;
}
