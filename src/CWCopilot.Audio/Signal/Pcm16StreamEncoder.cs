using System.Buffers.Binary;

namespace CWCopilot.Audio.Signal;

/// <summary>Непрерывное моно PCM16 с оконным sinc-фильтром против наложения спектра.</summary>
public sealed class Pcm16StreamEncoder(int sampleRate, int channels, int outputSampleRate = 16000)
{
    private const int Radius = 16;
    private readonly List<float> _samples = [];
    private double _position = Radius;

    public byte[] Push(ReadOnlySpan<float> samples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputSampleRate);
        if (samples.Length % channels != 0) throw new ArgumentException("Неполный аудиокадр.", nameof(samples));
        for (int offset = 0; offset < samples.Length; offset += channels)
        {
            double mono = 0;
            for (int channel = 0; channel < channels; channel++) mono += samples[offset + channel];
            _samples.Add((float)(mono / channels));
        }
        double step = sampleRate / (double)outputSampleRate;
        double cutoff = Math.Min(0.45, 0.45 / step);
        List<short> output = [];
        while (_position + Radius < _samples.Count)
        {
            double sum = 0;
            double weight = 0;
            int center = (int)_position;
            for (int index = center - Radius + 1; index <= center + Radius; index++)
            {
                double delta = index - _position;
                double argument = 2 * Math.PI * cutoff * delta;
                double sinc = Math.Abs(argument) < 1e-9 ? 1 : Math.Sin(argument) / argument;
                double coefficient = 2 * cutoff * sinc * (0.54 + 0.46 * Math.Cos(Math.PI * delta / Radius));
                sum += _samples[index] * coefficient;
                weight += coefficient;
            }
            output.Add((short)Math.Round(Math.Clamp(sum / weight, -1, 1) * short.MaxValue));
            _position += step;
        }
        int remove = Math.Max(0, (int)_position - Radius);
        _samples.RemoveRange(0, remove);
        _position -= remove;
        byte[] result = new byte[output.Count * sizeof(short)];
        for (int index = 0; index < output.Count; index++)
            BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(index * sizeof(short)), output[index]);
        return result;
    }
}
