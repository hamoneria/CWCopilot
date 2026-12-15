using System.Text;

using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom;

namespace CWCopilot.Radio.Icom.Civ;

public static class Icom7100Civ
{
    public const byte DefaultRadioAddress = 0x88;
    public const byte DefaultControllerAddress = 0xE0;

    public static CivFrame CreateReadSplitFrame() =>
        new(DefaultRadioAddress, DefaultControllerAddress, 0x0F);

    public static CivFrame CreateReadPowerMeterFrame() =>
        new(DefaultRadioAddress, DefaultControllerAddress, 0x15, [0x11]);

    public static CivFrame CreateReadSwrMeterFrame() =>
        new(DefaultRadioAddress, DefaultControllerAddress, 0x15, [0x12]);

    public static CivFrame CreateReadFrequencyFrame() =>
        new(DefaultRadioAddress, DefaultControllerAddress, ReadOperatingFrequencyCommand);

    public static CivFrame CreateReadModeFrame() =>
        new(DefaultRadioAddress, DefaultControllerAddress, ReadOperatingModeCommand);

    public static CivFrame CreateReadSquelchLevelFrame() =>
        new(DefaultRadioAddress, DefaultControllerAddress, ReadLevelCommand, [SquelchLevelSubcommand]);

    public static CivFrame CreateSetFrequencyFrame(RadioFrequency frequency)
    {
        long remaining = frequency.Hertz;
        byte[] data = new byte[5];
        for (int index = 0; index < data.Length; index++)
        {
            int lowDigit = (int)(remaining % 10);
            remaining /= 10;
            int highDigit = (int)(remaining % 10);
            remaining /= 10;
            data[index] = (byte)((highDigit << 4) | lowDigit);
        }

        if (remaining != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frequency),
                frequency,
                "CI-V operating frequency must fit into five BCD bytes.");
        }

        return new CivFrame(
            DefaultRadioAddress,
            DefaultControllerAddress,
            SetOperatingFrequencyCommand,
            data);
    }

    public static CivFrame CreateSetModeFrame(byte modeCode, byte filter)
    {
        if (filter is < 1 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(filter), filter, "Filter must be 1, 2, or 3.");
        }

        return new CivFrame(
            DefaultRadioAddress,
            DefaultControllerAddress,
            SetOperatingModeCommand,
            [modeCode, filter]);
    }

    public static CivFrame CreateSetSquelchLevelFrame(int level)
    {
        if (level is < 0 or > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(level), level, "Squelch level must be 0 to 255.");
        }

        byte hundreds = (byte)(level / 100);
        int remainder = level % 100;
        byte tensAndOnes = (byte)(((remainder / 10) << 4) | (remainder % 10));
        return new CivFrame(
            DefaultRadioAddress,
            DefaultControllerAddress,
            ReadLevelCommand,
            [SquelchLevelSubcommand, hundreds, tensAndOnes]);
    }

    public static CivFrame CreateSendCwMessageFrame(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        string normalized = message.ToUpperInvariant();
        if (normalized.Length > 30)
        {
            throw new ArgumentException("IC-7100 CW message cannot exceed 30 characters.", nameof(message));
        }

        if (normalized.Any(static character => !IsSupportedCwCharacter(character)))
        {
            throw new ArgumentException(
                "IC-7100 CW message contains an unsupported character.",
                nameof(message));
        }

        return new CivFrame(
            DefaultRadioAddress,
            DefaultControllerAddress,
            SendCwMessageCommand,
            Encoding.ASCII.GetBytes(normalized));
    }

    public static CivFrame CreateStopCwMessageFrame() =>
        new(
            DefaultRadioAddress,
            DefaultControllerAddress,
            SendCwMessageCommand,
            [0xFF]);

    public static CivFrame CreateReadTransceiverStatusFrame() =>
        new(
            DefaultRadioAddress,
            DefaultControllerAddress,
            TransceiverStatusCommand,
            [TransceiverStatusSubcommand]);

    public static CivFrame CreateReadBreakInModeFrame() =>
        new(
            DefaultRadioAddress,
            DefaultControllerAddress,
            FunctionCommand,
            [BreakInSubcommand]);

    public static CivFrame CreateSetBreakInModeFrame(Icom7100BreakInMode mode) =>
        new(
            DefaultRadioAddress,
            DefaultControllerAddress,
            FunctionCommand,
            [BreakInSubcommand, (byte)mode]);

    public static CivFrame CreateReadKeySpeedFrame() =>
        new(
            DefaultRadioAddress,
            DefaultControllerAddress,
            LevelCommand,
            [KeySpeedSubcommand]);

    public static CivFrame CreateReadRfPowerLevelFrame() =>
        new(
            DefaultRadioAddress,
            DefaultControllerAddress,
            LevelCommand,
            [RfPowerSubcommand]);

    public static CivFrame CreateSetKeySpeedFrame(int wordsPerMinute)
    {
        int level = Icom7100Protocol.EncodeKeySpeedLevel(wordsPerMinute);
        return CreateSetKeySpeedLevelFrame(level);
    }

    public static CivFrame CreateSetKeySpeedLevelFrame(int level)
    {
        if (level is < 0 or > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(level), level, "Key speed level must be 0 to 255.");
        }

        return new CivFrame(
            DefaultRadioAddress,
            DefaultControllerAddress,
            LevelCommand,
            [KeySpeedSubcommand, EncodeBcdHundreds(level), EncodeBcdTensAndOnes(level)]);
    }

    public static CivFrame CreateSetRfPowerLevelFrame(int level)
    {
        if (level is < 0 or > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(level), level, "RF power level must be 0 to 255.");
        }

        return new CivFrame(
            DefaultRadioAddress,
            DefaultControllerAddress,
            LevelCommand,
            [RfPowerSubcommand, EncodeBcdHundreds(level), EncodeBcdTensAndOnes(level)]);
    }

    private static bool IsSupportedCwCharacter(char character) =>
        character is >= 'A' and <= 'Z' or
            >= '0' and <= '9' or
            ' ' or '/' or '?' or '.' or '-' or ',' or ':' or '\'' or '(' or ')' or '=' or '+' or '"' or '@' or '^';

    private static byte EncodeBcdHundreds(int value) => (byte)(value / 100);

    private static byte EncodeBcdTensAndOnes(int value)
    {
        int remainder = value % 100;
        return (byte)(((remainder / 10) << 4) | (remainder % 10));
    }

    private const byte ReadOperatingFrequencyCommand = 0x03;
    private const byte ReadOperatingModeCommand = 0x04;
    private const byte SetOperatingFrequencyCommand = 0x05;
    private const byte SetOperatingModeCommand = 0x06;
    private const byte ReadLevelCommand = 0x14;
    private const byte SquelchLevelSubcommand = 0x03;
    private const byte SendCwMessageCommand = 0x17;
    private const byte TransceiverStatusCommand = 0x1C;
    private const byte TransceiverStatusSubcommand = 0x00;
    private const byte FunctionCommand = 0x16;
    private const byte BreakInSubcommand = 0x47;
    private const byte LevelCommand = 0x14;
    private const byte KeySpeedSubcommand = 0x0C;
    private const byte RfPowerSubcommand = 0x0A;
}
