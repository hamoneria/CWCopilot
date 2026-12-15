using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.UnitTests;

public sealed class Icom7100ProtocolTests
{
    [Fact]
    public void DecodeFrequencyReadsLittleEndianBcd()
    {
        CivFrame response = new(0xE0, 0x88, 0x03, [0x00, 0x00, 0x06, 0x14, 0x00]);

        RadioFrequency frequency = Icom7100Protocol.DecodeFrequency(response);

        Assert.Equal(14_060_000, frequency.Hertz);
    }

    [Theory]
    [InlineData(0x03, RadioMode.Cw)]
    [InlineData(0x07, RadioMode.CwReverse)]
    [InlineData(0x01, RadioMode.Usb)]
    public void DecodeModeMapsIcomMode(byte modeCode, RadioMode expected)
    {
        CivFrame response = new(0xE0, 0x88, 0x04, [modeCode, 0x01]);

        Assert.Equal(expected, Icom7100Protocol.DecodeMode(response));
    }

    [Fact]
    public void DecodeFrequencyRejectsInvalidBcd()
    {
        CivFrame response = new(0xE0, 0x88, 0x03, [0x00, 0x00, 0x0A, 0x14, 0x00]);

        Assert.Throws<FormatException>(() => Icom7100Protocol.DecodeFrequency(response));
    }

    [Fact]
    public void DecodeSquelchLevelReadsThreeDigitBcd()
    {
        CivFrame response = new(0xE0, 0x88, 0x14, [0x03, 0x02, 0x55]);

        int level = Icom7100Protocol.DecodeSquelchLevel(response);

        Assert.Equal(255, level);
    }

    [Fact]
    public void CreatesOfficialCivCwMessageAndStopFrames()
    {
        CivFrame send = Icom7100Civ.CreateSendCwMessageFrame("cq xx0test");
        CivFrame stop = Icom7100Civ.CreateStopCwMessageFrame();

        Assert.Equal(0x17, send.Command);
        Assert.Equal("CQ XX0TEST", System.Text.Encoding.ASCII.GetString(send.Data.Span));
        Assert.Equal([0xFF], stop.Data.ToArray());
    }

    [Theory]
    [InlineData(0x00, false)]
    [InlineData(0x01, true)]
    public void DecodesOfficialTransceiverRxTxStatus(byte status, bool expected)
    {
        CivFrame request = Icom7100Civ.CreateReadTransceiverStatusFrame();
        CivFrame response = new(0xE0, 0x88, 0x1C, [0x00, status]);

        Assert.Equal(0x1C, request.Command);
        Assert.Equal([0x00], request.Data.ToArray());
        Assert.Equal(expected, Icom7100Protocol.DecodeIsTransmitting(response));
    }

    [Fact]
    public void RejectsOversizedOrUnsupportedCwMessage()
    {
        Assert.Throws<ArgumentException>(() =>
            Icom7100Civ.CreateSendCwMessageFrame(new string('A', 31)));
        Assert.Throws<ArgumentException>(() =>
            Icom7100Civ.CreateSendCwMessageFrame("ТЕСТ"));
    }

    [Theory]
    [InlineData(6, 0x00, 0x00)]
    [InlineData(48, 0x02, 0x55)]
    public void EncodesIc7100KeySpeedEndpoints(int wpm, byte hundreds, byte tensAndOnes)
    {
        CivFrame frame = Icom7100Civ.CreateSetKeySpeedFrame(wpm);

        Assert.Equal(0x14, frame.Command);
        Assert.Equal([0x0C, hundreds, tensAndOnes], frame.Data.ToArray());
    }

    [Fact]
    public void EncodesSemiBreakInRequiredForCivCw()
    {
        CivFrame frame = Icom7100Civ.CreateSetBreakInModeFrame(Icom7100BreakInMode.Semi);

        Assert.Equal(0x16, frame.Command);
        Assert.Equal([0x47, 0x01], frame.Data.ToArray());
    }
}
