using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Radio.Xiegu.X6100;

public static class X6100Protocol
{
    public static RadioFrequency DecodeFrequency(CivFrame frame)
    {
        Validate(frame, 0x03);
        if (frame.Data.Length != 5)
        {
            throw new FormatException("X6100 frequency response must contain five BCD bytes.");
        }

        long frequency = 0;
        long multiplier = 1;
        foreach (byte value in frame.Data.Span)
        {
            int low = value & 0x0F;
            int high = value >> 4;
            if (low > 9 || high > 9)
            {
                throw new FormatException("X6100 frequency response contains invalid BCD.");
            }

            frequency += ((high * 10L) + low) * multiplier;
            multiplier *= 100;
        }

        return new RadioFrequency(frequency);
    }

    public static (RadioMode Mode, byte ModeCode, byte Filter) DecodeMode(CivFrame frame)
    {
        Validate(frame, 0x04);
        if (frame.Data.Length < 1)
        {
            throw new FormatException("X6100 mode response is empty.");
        }

        byte code = frame.Data.Span[0];
        RadioMode mode = code switch
        {
            0x00 => RadioMode.Lsb,
            0x01 => RadioMode.Usb,
            0x02 => RadioMode.Am,
            0x03 => RadioMode.Cw,
            0x05 => RadioMode.Fm,
            0x07 => RadioMode.CwReverse,
            _ => throw new FormatException($"Unsupported X6100 mode code: 0x{code:X2}.")
        };
        byte filter = frame.Data.Length > 1 ? frame.Data.Span[1] : (byte)1;
        if (filter is < 1 or > 3)
        {
            throw new FormatException($"Unsupported X6100 filter code: 0x{filter:X2}.");
        }

        return (mode, code, filter);
    }

    public static int DecodeSquelch(CivFrame frame)
    {
        Validate(frame, 0x14);
        if (frame.Data.Length != 3 || frame.Data.Span[0] != 0x03)
        {
            throw new FormatException("X6100 squelch response has unexpected data.");
        }

        int hundreds = frame.Data.Span[1];
        int tens = frame.Data.Span[2] >> 4;
        int ones = frame.Data.Span[2] & 0x0F;
        int value = (hundreds * 100) + (tens * 10) + ones;
        if (hundreds > 2 || tens > 9 || ones > 9 || value > 255)
        {
            throw new FormatException("X6100 squelch response contains invalid BCD.");
        }

        return value;
    }

    public static bool DecodeTransmitState(CivFrame frame)
    {
        Validate(frame, 0x1C);
        ReadOnlySpan<byte> data = frame.Data.Span;
        byte state = data.Length switch
        {
            1 => data[0],
            2 when data[0] == 0x00 => data[1],
            _ => throw new FormatException("X6100 T/RX response has unexpected data.")
        };
        return state != 0;
    }

    public static bool IsX6100Identity(CivFrame frame)
    {
        Validate(frame, 0x1D);
        return frame.Data.Length >= 3 &&
            frame.Data.Span[0] == 0x19 &&
            frame.Data.Span[1] == 0x61 &&
            frame.Data.Span[2] == 0x00;
    }

    private static void Validate(CivFrame frame, byte command)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.DestinationAddress != X6100Civ.DefaultControllerAddress ||
            frame.SourceAddress != X6100Civ.DefaultRadioAddress ||
            frame.Command != command)
        {
            throw new FormatException("Unexpected X6100 CI-V response header.");
        }
    }
}
