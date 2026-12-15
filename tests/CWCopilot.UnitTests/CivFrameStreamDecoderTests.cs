using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.UnitTests;

public sealed class CivFrameStreamDecoderTests
{
    [Fact]
    public void PushExtractsFramesAcrossChunksAndIgnoresEchoNoise()
    {
        CivFrameStreamDecoder decoder = new();

        IReadOnlyList<CivFrame> first = decoder.Push([0x00, 0x7F, 0xFE]);
        IReadOnlyList<CivFrame> second = decoder.Push(
        [
            0xFE, 0xFE, 0x88, 0xE0, 0x03, 0xFD,
            0xFE, 0xFE, 0xE0, 0x88, 0x04, 0x03, 0xFD
        ]);

        Assert.Empty(first);
        Assert.Equal(2, second.Count);
        Assert.Equal(0x88, second[0].DestinationAddress);
        Assert.Equal(0xE0, second[1].DestinationAddress);
        Assert.Equal(0x04, second[1].Command);
        Assert.Equal([0x03], second[1].Data.ToArray());
    }

    [Fact]
    public void PushRecoversAfterOversizedMalformedFrame()
    {
        CivFrameStreamDecoder decoder = new();
        byte[] malformed = new byte[300];
        malformed[0] = 0xFE;
        malformed[1] = 0xFE;

        Assert.Empty(decoder.Push(malformed));

        IReadOnlyList<CivFrame> frames = decoder.Push([0xFE, 0xFE, 0xE0, 0x88, 0x03, 0xFD]);
        Assert.Single(frames);
    }
}

