using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.UnitTests;

public sealed class CivFrameCodecTests
{
    [Fact]
    public void EncodeBuildsIcomReadFrequencyFrame()
    {
        CivFrame frame = Icom7100Civ.CreateReadFrequencyFrame();

        byte[] encoded = CivFrameCodec.Encode(frame);

        Assert.Equal([0xFE, 0xFE, 0x88, 0xE0, 0x03, 0xFD], encoded);
    }

    [Fact]
    public void EncodeBuildsIcomSetFrequencyFrameWithLittleEndianBcd()
    {
        CivFrame frame = Icom7100Civ.CreateSetFrequencyFrame(new RadioFrequency(144_050_000));

        byte[] encoded = CivFrameCodec.Encode(frame);

        Assert.Equal(
            [0xFE, 0xFE, 0x88, 0xE0, 0x05, 0x00, 0x00, 0x05, 0x44, 0x01, 0xFD],
            encoded);
    }

    [Fact]
    public void EncodeBuildsIcomSetCwModeFrame()
    {
        CivFrame frame = Icom7100Civ.CreateSetModeFrame(modeCode: 0x03, filter: 1);

        byte[] encoded = CivFrameCodec.Encode(frame);

        Assert.Equal([0xFE, 0xFE, 0x88, 0xE0, 0x06, 0x03, 0x01, 0xFD], encoded);
    }

    [Fact]
    public void EncodeBuildsIcomSetSquelchLevelFrame()
    {
        CivFrame frame = Icom7100Civ.CreateSetSquelchLevelFrame(128);

        byte[] encoded = CivFrameCodec.Encode(frame);

        Assert.Equal([0xFE, 0xFE, 0x88, 0xE0, 0x14, 0x03, 0x01, 0x28, 0xFD], encoded);
    }

    [Fact]
    public void DecodeReadsAddressesCommandAndData()
    {
        byte[] encoded = [0xFE, 0xFE, 0xE0, 0x88, 0x03, 0x00, 0x60, 0x40, 0x01, 0xFD];

        bool decoded = CivFrameCodec.TryDecode(encoded, out CivFrame? frame, out CivFrameDecodeError error);

        Assert.True(decoded);
        Assert.Equal(CivFrameDecodeError.None, error);
        Assert.NotNull(frame);
        Assert.Equal(0xE0, frame.DestinationAddress);
        Assert.Equal(0x88, frame.SourceAddress);
        Assert.Equal(0x03, frame.Command);
        Assert.Equal([0x00, 0x60, 0x40, 0x01], frame.Data.ToArray());
    }

    [Fact]
    public void FrameCopiesCallerData()
    {
        byte[] source = [0x01, 0x02];
        CivFrame frame = new(0x88, 0xE0, 0x03, source);

        source[0] = 0xFF;

        Assert.Equal([0x01, 0x02], frame.Data.ToArray());
    }

    [Theory]
    [MemberData(nameof(InvalidFrames))]
    public void DecodeRejectsMalformedFrame(
        byte[] encoded,
        CivFrameDecodeError expectedError)
    {
        bool decoded = CivFrameCodec.TryDecode(encoded, out CivFrame? frame, out CivFrameDecodeError error);

        Assert.False(decoded);
        Assert.Null(frame);
        Assert.Equal(expectedError, error);
    }

    public static TheoryData<byte[], CivFrameDecodeError> InvalidFrames => new()
    {
        { [0xFE, 0xFE, 0x88], CivFrameDecodeError.TooShort },
        { [0x00, 0xFE, 0x88, 0xE0, 0x03, 0xFD], CivFrameDecodeError.InvalidPreamble },
        { [0xFE, 0xFE, 0x88, 0xE0, 0x03, 0x00], CivFrameDecodeError.MissingTerminator }
    };
}
