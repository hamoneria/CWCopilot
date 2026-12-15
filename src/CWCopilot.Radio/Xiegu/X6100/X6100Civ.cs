using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Radio.Xiegu.X6100;

/// <summary>
/// Documented CI-V subset implemented by the Xiegu X6100.
/// </summary>
public static class X6100Civ
{
    public const byte DefaultRadioAddress = 0xA4;
    public const byte DefaultControllerAddress = 0xE0;

    public static CivFrame ReadFrequency() =>
        new(DefaultRadioAddress, DefaultControllerAddress, 0x03);

    public static CivFrame ReadMode() =>
        new(DefaultRadioAddress, DefaultControllerAddress, 0x04);

    public static CivFrame ReadSquelch() =>
        new(DefaultRadioAddress, DefaultControllerAddress, 0x14, [0x03]);

    public static CivFrame ReadTransceiverId() =>
        new(DefaultRadioAddress, DefaultControllerAddress, 0x1D, [0x19]);

    public static CivFrame ReadTransmitState() =>
        new(DefaultRadioAddress, DefaultControllerAddress, 0x1C, [0x00]);

    public static CivFrame SetFrequency(RadioFrequency frequency)
    {
        X6100Capabilities.EnsureReceiveFrequencySupported(frequency);
        long remaining = frequency.Hertz;
        byte[] data = new byte[5];
        for (int index = 0; index < data.Length; index++)
        {
            int low = (int)(remaining % 10);
            remaining /= 10;
            int high = (int)(remaining % 10);
            remaining /= 10;
            data[index] = (byte)((high << 4) | low);
        }

        if (remaining != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frequency),
                "X6100 CI-V frequency must fit into five BCD bytes.");
        }

        return new CivFrame(DefaultRadioAddress, DefaultControllerAddress, 0x05, data);
    }

    public static CivFrame SetMode(RadioMode mode, byte filter)
    {
        X6100Capabilities.EnsureModeSupported(mode);
        if (filter is < 1 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(filter));
        }

        byte code = mode switch
        {
            RadioMode.Lsb => 0x00,
            RadioMode.Usb => 0x01,
            RadioMode.Am => 0x02,
            RadioMode.Cw => 0x03,
            RadioMode.Fm => 0x05,
            RadioMode.CwReverse => 0x07,
            _ => throw new ArgumentOutOfRangeException(
                nameof(mode),
                "The X6100 CI-V subset does not support this mode.")
        };
        return new CivFrame(DefaultRadioAddress, DefaultControllerAddress, 0x06, [code, filter]);
    }

    public static CivFrame SetSquelch(int level)
    {
        if (level is < 0 or > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(level));
        }

        return new CivFrame(
            DefaultRadioAddress,
            DefaultControllerAddress,
            0x14,
            [0x03, (byte)(level / 100), EncodeTensAndOnes(level)]);
    }

    private static byte EncodeTensAndOnes(int value)
    {
        int remainder = value % 100;
        return (byte)(((remainder / 10) << 4) | (remainder % 10));
    }
}
