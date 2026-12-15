using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Radio.Icom;

public static class Icom7100Protocol
{
    public static RadioFrequency DecodeFrequency(CivFrame response)
    {
        ValidateResponse(response, expectedCommand: 0x03);
        if (response.Data.Length != 5)
        {
            throw new FormatException("IC-7100 frequency response must contain five BCD bytes.");
        }

        long frequency = 0;
        long multiplier = 1;
        foreach (byte value in response.Data.Span)
        {
            int lowDigit = value & 0x0F;
            int highDigit = (value >> 4) & 0x0F;
            if (lowDigit > 9 || highDigit > 9)
            {
                throw new FormatException("IC-7100 frequency response contains invalid BCD data.");
            }

            frequency += ((highDigit * 10L) + lowDigit) * multiplier;
            multiplier *= 100;
        }

        return new RadioFrequency(frequency);
    }

    public static RadioMode DecodeMode(CivFrame response)
        => DecodeModeSetting(response).Mode;

    public static Icom7100ModeSetting DecodeModeSetting(CivFrame response)
    {
        ValidateResponse(response, expectedCommand: 0x04);
        if (response.Data.Length < 1)
        {
            throw new FormatException("IC-7100 mode response does not contain a mode byte.");
        }

        byte modeCode = response.Data.Span[0];
        RadioMode mode = modeCode switch
        {
            0x00 => RadioMode.Lsb,
            0x01 => RadioMode.Usb,
            0x02 => RadioMode.Am,
            0x03 => RadioMode.Cw,
            0x04 => RadioMode.Data,
            0x05 => RadioMode.Fm,
            0x07 => RadioMode.CwReverse,
            0x08 => RadioMode.Data,
            0x17 => RadioMode.Data,
            byte unsupportedMode => throw new FormatException(
                $"Unsupported IC-7100 mode code: 0x{unsupportedMode:X2}.")
        };

        byte filter = response.Data.Length >= 2 ? response.Data.Span[1] : (byte)1;
        if (filter is < 1 or > 3)
        {
            throw new FormatException($"Unsupported IC-7100 filter code: 0x{filter:X2}.");
        }

        return new Icom7100ModeSetting(mode, modeCode, filter);
    }

    public static byte EncodeMode(RadioMode mode) => mode switch
    {
        RadioMode.Lsb => 0x00,
        RadioMode.Usb => 0x01,
        RadioMode.Am => 0x02,
        RadioMode.Cw => 0x03,
        RadioMode.Data => 0x04,
        RadioMode.Fm => 0x05,
        RadioMode.CwReverse => 0x07,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported IC-7100 mode.")
    };

    public static int DecodeSquelchLevel(CivFrame response)
    {
        ValidateResponse(response, expectedCommand: 0x14);
        if (response.Data.Length != 3 || response.Data.Span[0] != 0x03)
        {
            throw new FormatException("IC-7100 squelch response has unexpected data.");
        }

        byte hundreds = response.Data.Span[1];
        byte tensAndOnes = response.Data.Span[2];
        int tens = (tensAndOnes >> 4) & 0x0F;
        int ones = tensAndOnes & 0x0F;
        if (hundreds > 2 || tens > 9 || ones > 9)
        {
            throw new FormatException("IC-7100 squelch response contains invalid BCD data.");
        }

        int level = (hundreds * 100) + (tens * 10) + ones;
        if (level > 255)
        {
            throw new FormatException("IC-7100 squelch response is outside the supported range.");
        }

        return level;
    }

    public static Icom7100BreakInMode DecodeBreakInMode(CivFrame response)
    {
        ValidateResponse(response, expectedCommand: 0x16);
        if (response.Data.Length != 2 || response.Data.Span[0] != 0x47)
        {
            throw new FormatException("IC-7100 break-in response has unexpected data.");
        }

        return response.Data.Span[1] switch
        {
            0 => Icom7100BreakInMode.Off,
            1 => Icom7100BreakInMode.Semi,
            2 => Icom7100BreakInMode.Full,
            byte unsupported => throw new FormatException(
                $"Unsupported IC-7100 break-in mode: 0x{unsupported:X2}.")
        };
    }

    public static int DecodeKeySpeedLevel(CivFrame response)
        => DecodeLevel(response, subcommand: 0x0C, "key speed");

    public static int DecodeRfPowerLevel(CivFrame response)
        => DecodeLevel(response, subcommand: 0x0A, "RF power");

    public static int DecodePowerMeter(CivFrame response) =>
        DecodeLevel(response, 0x11, "Po", command: 0x15);

    public static int DecodeSwrMeter(CivFrame response) =>
        DecodeLevel(response, 0x12, "SWR", command: 0x15);

    public static Icom7100SplitMode DecodeSplitMode(CivFrame response)
    {
        ValidateResponse(response, 0x0F);
        if (response.Data.Length != 1) return Icom7100SplitMode.Unknown;
        return response.Data.Span[0] switch
        {
            0x00 => Icom7100SplitMode.Simplex,
            0x01 => Icom7100SplitMode.Split,
            0x11 => Icom7100SplitMode.DupMinus,
            0x12 => Icom7100SplitMode.DupPlus,
            _ => Icom7100SplitMode.Unknown
        };
    }

    public static bool DecodeIsTransmitting(CivFrame response)
    {
        ValidateResponse(response, expectedCommand: 0x1C);
        if (response.Data.Length != 2 || response.Data.Span[0] != 0x00)
        {
            throw new FormatException("IC-7100 transceiver status response has unexpected data.");
        }

        return response.Data.Span[1] switch
        {
            0x00 => false,
            0x01 => true,
            byte unsupported => throw new FormatException(
                $"Unsupported IC-7100 transceiver status: 0x{unsupported:X2}.")
        };
    }

    public static int EncodeKeySpeedLevel(int wordsPerMinute)
    {
        if (wordsPerMinute is < 6 or > 48)
        {
            throw new ArgumentOutOfRangeException(
                nameof(wordsPerMinute),
                wordsPerMinute,
                "IC-7100 key speed must be 6 to 48 WPM.");
        }

        return (int)Math.Round(
            (wordsPerMinute - 6) * (255d / 42d),
            MidpointRounding.AwayFromZero);
    }

    private static int DecodeLevel(CivFrame response, byte subcommand, string description, byte command = 0x14)
    {
        ValidateResponse(response, command);
        if (response.Data.Length != 3 || response.Data.Span[0] != subcommand)
        {
            throw new FormatException($"IC-7100 {description} response has unexpected data.");
        }

        byte hundreds = response.Data.Span[1];
        byte tensAndOnes = response.Data.Span[2];
        int tens = (tensAndOnes >> 4) & 0x0F;
        int ones = tensAndOnes & 0x0F;
        int level = (hundreds * 100) + (tens * 10) + ones;
        if (hundreds > 2 || tens > 9 || ones > 9 || level > 255)
        {
            throw new FormatException($"IC-7100 {description} response contains invalid BCD data.");
        }

        return level;
    }

    private static void ValidateResponse(CivFrame response, byte expectedCommand)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.DestinationAddress != Icom7100Civ.DefaultControllerAddress ||
            response.SourceAddress != Icom7100Civ.DefaultRadioAddress ||
            response.Command != expectedCommand)
        {
            throw new FormatException("Unexpected CI-V response header.");
        }
    }
}
