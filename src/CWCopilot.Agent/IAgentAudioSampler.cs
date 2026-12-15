using CWCopilot.Audio.Diagnostics;

namespace CWCopilot.Agent;

public interface IAgentAudioSampler : IAsyncDisposable
{
    // Метка содержимого PCM после очистки. Старые адаптеры используют консервативную проверку CaptureAsync.
    long? BufferGeneration => null;

    Task StartAsync(TimeSpan warmupDuration, CancellationToken cancellationToken = default);

    Task<WasapiSampleBlock> CaptureAsync(
        TimeSpan duration,
        CancellationToken cancellationToken = default);

    // Очистка накопленного PCM не закрывает устройство и не запускает новый захват.
    void DiscardBufferedAudio() { }

    // Сетевой вход подтверждает новую границу PCM до возобновления декодера.
    // Локальный WASAPI очищает очередь сразу и не требует дополнительного ожидания.
    ValueTask DiscardBufferedAudioAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DiscardBufferedAudio();
        return ValueTask.CompletedTask;
    }
}
