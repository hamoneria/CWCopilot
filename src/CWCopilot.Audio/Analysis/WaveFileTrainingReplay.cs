using System.Buffers.Binary;
using CWCopilot.Audio.Signal;
using NAudio.Wave;

namespace CWCopilot.Audio.Analysis;

public static class WaveFileTrainingReplay
{
    public static float[] Read(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using AudioFileReader reader = new(filePath);
        if (reader.TotalTime <= TimeSpan.Zero || reader.TotalTime > TimeSpan.FromSeconds(60))
            throw new ArgumentException("Для учебного эфира выберите WAV длительностью до 60 секунд.", nameof(filePath));
        Pcm16StreamEncoder encoder = new(reader.WaveFormat.SampleRate, reader.WaveFormat.Channels, 8000);
        List<float> output = [];
        float[] block = new float[reader.WaveFormat.SampleRate / 10 * reader.WaveFormat.Channels];
        int count;
        while ((count = reader.Read(block, 0, block.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] pcm = encoder.Push(block.AsSpan(0, count));
            for (int index = 0; index < pcm.Length; index += 2)
                output.Add(BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(index)) / (float)short.MaxValue);
            if (output.Count > 480000) throw new InvalidDataException("Запись превышает 60 секунд.");
        }
        if (output.Count == 0) throw new InvalidDataException("В WAV нет аудиоданных.");
        return output.ToArray();
    }
}
