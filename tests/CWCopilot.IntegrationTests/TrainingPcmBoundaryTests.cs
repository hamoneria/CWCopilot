using CWCopilot.Agent;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;
using CWCopilot.Audio.Signal;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace CWCopilot.IntegrationTests;

public sealed class TrainingPcmBoundaryTests
{
    [Theory]
    [InlineData(0, "XX1TEST UR 599 K")]
    [InlineData(400, "XX1TEST UR 599 K")]
    [InlineData(799, "XX1TEST UR 599 K")]
    [InlineData(799, "XX0TEST DE XX1TEST R UR RST 599 599 BK")]
    public async Task AutomaticToneAcquisitionPreservesFirstDashWithPartialCapture(int partialSamples, string expected)
    {
        float[] signal = CwPcmGenerator.Generate(expected, 24);
        int idleSamples = 8000 + partialSamples;
        float[] pcm = new float[idleSamples + signal.Length + 20000];
        // Слабая несущая уже существует до появления более сильного CW-сигнала.
        // Размер последнего кадра до него воспроизводит неполные сетевые выборки.
        for (int i = 0; i < pcm.Length; i++)
            pcm[i] = (float)(0.001 * Math.Sin(2 * Math.PI * 400 * i / 8000));
        for (int i = 0; i < signal.Length; i++) pcm[idleSamples + i] += signal[i];
        Queue<float[]> chunks = new();
        for (int start = 0; start < pcm.Length;)
        {
            int count = Math.Min(800, pcm.Length - start);
            if (start < idleSamples) count = Math.Min(count, idleSamples - start);
            chunks.Enqueue(pcm.AsSpan(start, count).ToArray());
            start += count;
        }

        // Используем настоящий монитор сервера: тест должен заметить сброс декодера
        // именно в производственной цепочке, а не повторять её реализацию в тесте.
        string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-pcm-boundary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Icom7100SettingsStore hardware = new(Path.Combine(directory, "hardware.json"));
            await hardware.SaveAsync(new(AudioInputId: "synthetic-pcm", AudioInputDisplayName: "Synthetic PCM"));
            AgentStationProfileStore profiles = new(Path.Combine(directory, "stations.json"), hardware.FilePath,
                Path.Combine(directory, "operator.json"));
            AgentRuntimeState state = new(TimeProvider.System);
            OperatorLeaseManager leases = new(TimeProvider.System);
            state.UpdateRadio(new("Synthetic", AgentDeviceConnectionState.Connected, 14_060_000, "Cw", false, true, null), leases.GetSummary());
            AgentEventHub hub = new(TimeProvider.System);
            await using BoundarySampler sampler = new(chunks);
            await using AgentAudioMonitorSession monitor = new(profiles, sampler, sampler, state, leases, hub,
                NullLogger<AgentAudioMonitorSession>.Instance);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            Task<AgentDecodedCwMessage> decoded = ReadDecodedAsync(hub, deadline.Token);
            await monitor.StartAsync(deadline.Token);
            AgentDecodedCwMessage result = await decoded;
            Assert.Equal(expected, result.Text);
            Assert.InRange(result.Confidence, 0.65, 1);
            await monitor.StopAsync(deadline.Token);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static async Task<AgentDecodedCwMessage> ReadDecodedAsync(AgentEventHub hub, CancellationToken token)
    {
        await foreach (AgentEvent item in hub.Subscribe(token))
            if (item.DecodedCw is not null) return item.DecodedCw;
        throw new InvalidOperationException("Не получена завершённая CW-реплика.");
    }

    private sealed class BoundarySampler(Queue<float[]> chunks) : IAgentAudioSampler, IAgentAudioSamplerFactory, IAudioDeviceDiscovery
    {
        public IAgentAudioSampler Create(string deviceId) => this;
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() =>
            [new("synthetic-pcm", "Synthetic PCM", AudioDeviceFlow.Input, true)];
        public Task StartAsync(TimeSpan warmupDuration, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public async Task<WasapiSampleBlock> CaptureAsync(TimeSpan duration, CancellationToken cancellationToken = default)
        {
            if (chunks.TryDequeue(out float[]? block)) return new(8000, 1, block);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Исчерпаны синтетические аудиокадры.");
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
