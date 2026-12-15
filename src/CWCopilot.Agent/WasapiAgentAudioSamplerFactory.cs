using CWCopilot.Audio.Diagnostics;

namespace CWCopilot.Agent;

public sealed class WasapiAgentAudioSamplerFactory : IAgentAudioSamplerFactory
{
    public IAgentAudioSampler Create(string deviceId) => new Adapter(deviceId);

    private sealed class Adapter(string deviceId) : IAgentAudioSampler
    {
        private readonly WasapiInputSampler _sampler = new(deviceId);
        public long? BufferGeneration => _sampler.BufferGeneration;

        public Task StartAsync(
            TimeSpan warmupDuration,
            CancellationToken cancellationToken = default) =>
            _sampler.StartAsync(warmupDuration, cancellationToken);

        public Task<WasapiSampleBlock> CaptureAsync(
            TimeSpan duration,
            CancellationToken cancellationToken = default) =>
            _sampler.CaptureAsync(duration, cancellationToken);

        public ValueTask DisposeAsync() => _sampler.DisposeAsync();

        public void DiscardBufferedAudio() => _sampler.DiscardBufferedAudio();
    }
}
