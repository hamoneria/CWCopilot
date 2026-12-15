using System.Buffers.Binary;
using System.Runtime.InteropServices;
using CWCopilot.Audio.Signal;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Domain.Transmission;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CWCopilot.Audio.Diagnostics;

public sealed class WasapiCwAudioOutput : ICwAudioOutput
{
    public IPreparedCwAudio Prepare(string endpointId, MorseKeyingPlan plan, int toneHz, int levelPercent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        if (levelPercent is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(levelPercent));
        using MMDeviceEnumerator devices = new();
        MMDevice? device = null;
        WasapiOut? player = null;
        RawSourceWaveStream? source = null;
        try
        {
            device = devices.GetDevice(endpointId);
            if (device.DataFlow != DataFlow.Render || device.State != DeviceState.Active)
                throw new InvalidOperationException("Выбранный USB-аудиовыход трансивера недоступен.");
            WaveFormat? format = null;
            using (AudioClient client = device.AudioClient)
            {
                foreach (int sampleRate in new[] { 48000, 44100, 16000 })
                {
                    foreach (int channels in new[] { 2, 1 })
                    {
                        WaveFormat candidate = new(sampleRate, 16, channels);
                        if (client.IsFormatSupported(AudioClientShareMode.Exclusive, candidate)) { format = candidate; break; }
                    }
                    if (format is not null) break;
                }
            }
            if (format is null) throw new InvalidOperationException("USB-аудиовыход не поддерживает монопольный вывод PCM16.");
            float[] samples = CwPcmGenerator.Generate(plan, toneHz, format.SampleRate);
            byte[] pcm = new byte[samples.Length * format.BlockAlign];
            for (int i = 0; i < samples.Length; i++)
            {
                short value = (short)Math.Round(samples[i] * short.MaxValue * levelPercent / 100d);
                for (int channel = 0; channel < format.Channels; channel++)
                    BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * format.BlockAlign + 2 * channel), value);
            }
            source = new(new MemoryStream(pcm, writable: false), format);
            player = new(device, AudioClientShareMode.Exclusive, false, 80);
            player.Init(source);
            return new Playback(device, player, source);
        }
        catch (Exception exception)
        {
            player?.Dispose();
            source?.Dispose();
            device?.Dispose();
            if (exception is COMException or NAudio.MmException)
                throw new IOException("Не удалось открыть выбранный USB-аудиовыход. Проверьте устройство и закройте программы, которые его используют.", exception);
            throw;
        }
    }

    private sealed class Playback(MMDevice device, WasapiOut player, RawSourceWaveStream source) : IPreparedCwAudio
    {
        public async Task PlayAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            void Stopped(object? sender, StoppedEventArgs args)
            {
                if (args.Exception is { } error) completed.TrySetException(new IOException("Прервалось воспроизведение USB-CW.", error));
                else completed.TrySetResult();
            }
            player.PlaybackStopped += Stopped;
            try
            {
                player.Play();
                await completed.Task.WaitAsync(token).ConfigureAwait(false);
                if (source.Position != source.Length) throw new IOException("USB-аудиовыход остановился до окончания сообщения.");
            }
            finally { player.PlaybackStopped -= Stopped; }
        }

        public void Dispose()
        {
            try { player.Dispose(); }
            finally { source.Dispose(); device.Dispose(); }
        }
    }
}
