using System.Buffers.Binary;

namespace CWCopilot.Audio.Signal;

public static class PcmSampleDecoder
{
    public static float[] Decode(
        ReadOnlySpan<byte> bytes,
        int bitsPerSample,
        AudioSampleEncoding encoding)
    {
        int bytesPerSample = bitsPerSample / 8;
        if (bitsPerSample % 8 != 0 || bytesPerSample == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bitsPerSample));
        }

        int sampleCount = bytes.Length / bytesPerSample;
        float[] samples = new float[sampleCount];
        for (int index = 0; index < sampleCount; index++)
        {
            ReadOnlySpan<byte> sample = bytes.Slice(index * bytesPerSample, bytesPerSample);
            samples[index] = DecodeSample(sample, bitsPerSample, encoding);
        }

        return samples;
    }

    private static float DecodeSample(
        ReadOnlySpan<byte> sample,
        int bitsPerSample,
        AudioSampleEncoding encoding) =>
        (encoding, bitsPerSample) switch
        {
            (AudioSampleEncoding.PcmInteger, 16) =>
                BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
            (AudioSampleEncoding.PcmInteger, 24) => DecodePcm24(sample),
            (AudioSampleEncoding.PcmInteger, 32) =>
                BinaryPrimitives.ReadInt32LittleEndian(sample) / 2_147_483_648f,
            (AudioSampleEncoding.IeeeFloat, 32) =>
                BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(sample)),
            _ => throw new NotSupportedException(
                $"Unsupported audio sample format: {encoding}, {bitsPerSample} bit.")
        };

    private static float DecodePcm24(ReadOnlySpan<byte> sample)
    {
        int value = sample[0] | (sample[1] << 8) | (sample[2] << 16);
        if ((value & 0x0080_0000) != 0)
        {
            value |= unchecked((int)0xFF00_0000);
        }

        return value / 8_388_608f;
    }
}

