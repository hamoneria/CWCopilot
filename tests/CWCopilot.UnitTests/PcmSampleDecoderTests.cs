using CWCopilot.Audio.Signal;

namespace CWCopilot.UnitTests;

public sealed class PcmSampleDecoderTests
{
    [Fact]
    public void DecodeReadsPcm16Samples()
    {
        byte[] bytes = [0x00, 0x80, 0x00, 0x00, 0xFF, 0x7F];

        float[] samples = PcmSampleDecoder.Decode(bytes, 16, AudioSampleEncoding.PcmInteger);

        Assert.Equal(-1f, samples[0]);
        Assert.Equal(0f, samples[1]);
        Assert.InRange(samples[2], 0.9999f, 1f);
    }

    [Fact]
    public void DecodeReadsPcm24SignExtension()
    {
        byte[] bytes = [0x00, 0x00, 0x80, 0xFF, 0xFF, 0x7F];

        float[] samples = PcmSampleDecoder.Decode(bytes, 24, AudioSampleEncoding.PcmInteger);

        Assert.Equal(-1f, samples[0]);
        Assert.InRange(samples[1], 0.9999f, 1f);
    }

    [Fact]
    public void DecodeReadsIeeeFloatSamples()
    {
        byte[] bytes = new byte[8];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), -0.5f);
        BitConverter.TryWriteBytes(bytes.AsSpan(4, 4), 0.25f);

        float[] samples = PcmSampleDecoder.Decode(bytes, 32, AudioSampleEncoding.IeeeFloat);

        Assert.Equal([-0.5f, 0.25f], samples);
    }
}

