namespace CWCopilot.Radio.Icom.Civ;

public static class CivFrameCodec
{
    public const byte Preamble = 0xFE;
    public const byte Terminator = 0xFD;
    public const int MinimumFrameLength = 6;

    public static byte[] Encode(CivFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        byte[] encoded = new byte[MinimumFrameLength + frame.Data.Length];
        encoded[0] = Preamble;
        encoded[1] = Preamble;
        encoded[2] = frame.DestinationAddress;
        encoded[3] = frame.SourceAddress;
        encoded[4] = frame.Command;
        frame.Data.Span.CopyTo(encoded.AsSpan(5));
        encoded[^1] = Terminator;
        return encoded;
    }

    public static bool TryDecode(
        ReadOnlySpan<byte> encoded,
        out CivFrame? frame,
        out CivFrameDecodeError error)
    {
        frame = null;

        if (encoded.Length < MinimumFrameLength)
        {
            error = CivFrameDecodeError.TooShort;
            return false;
        }

        if (encoded[0] != Preamble || encoded[1] != Preamble)
        {
            error = CivFrameDecodeError.InvalidPreamble;
            return false;
        }

        if (encoded[^1] != Terminator)
        {
            error = CivFrameDecodeError.MissingTerminator;
            return false;
        }

        frame = new CivFrame(
            encoded[2],
            encoded[3],
            encoded[4],
            encoded[5..^1]);
        error = CivFrameDecodeError.None;
        return true;
    }
}

