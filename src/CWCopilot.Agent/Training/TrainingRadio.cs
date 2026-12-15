using System.Net.Http.Json;
using System.Text;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Discovery;
using CWCopilot.Audio.Signal;
using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Domain.Transmission;
using CWCopilot.Radio.Discovery;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;
using CWCopilot.Radio.Xiegu.X6100;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Agent.Training;

// Единственная точка подмены оборудования. SerialPort и WASAPI здесь не создаются.
public sealed class TrainingRadio : IIcom7100SessionTransportFactory, IAgentAudioSamplerFactory,
    IAudioDeviceDiscovery, ISerialPortDiscovery, ICwAudioOutput, IDisposable
{
    public const string AudioId = "training-pcm";
    public const string OutputId = "training-cw-output";
    public const string PortId = "TRAINING";
    private readonly TrainingStationOptions _options;
    private readonly HttpClient _http;
    private readonly TrainingEther? _ether;
    private readonly TimeProvider _clock;
    private byte[] _frequency = Icom7100Civ.CreateSetFrequencyFrame(new RadioFrequency(14_060_000)).Data.ToArray();
    private byte[] _mode = [3, 1];
    private readonly Dictionary<byte, byte[]> _levels = new()
    {
        [0x03] = [0, 0],
        [0x0A] = [0, 0x25],
        [0x0C] = [0, 0x85]
    };
    private byte _breakIn;
    private byte[] _dataMode = [0, 1];
    private readonly Dictionary<(byte Command, byte Subcommand), byte> _switches = new()
    { [(0x21, 0x02)] = 0, [(0x16, 0x44)] = 0, [(0x16, 0x46)] = 0 };
    private long _txStart;
    private TimeSpan _txDuration;
    private readonly object _sync = new();
    private TaskCompletionSource _catRecovery =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool CatDisconnected { get; set; }
    public bool AudioDisconnected { get; set; }
    public int CatResponseDelayMilliseconds { get; set; }
    public bool StallCatDuringTransmitStatus { get; set; }
    public bool StuckTransmit { get; set; }

    public TrainingRadio(TrainingStationOptions options, TrainingEther? ether = null, TimeProvider? clock = null)
    {
        _options = options;
        _ether = options.HostsRoom ? ether : null;
        _clock = clock ?? TimeProvider.System;
        _http = new HttpClient { BaseAddress = options.RoomUri, Timeout = TimeSpan.FromSeconds(3) };
        if (!string.IsNullOrEmpty(options.RoomToken)) _http.DefaultRequestHeaders.Add(AgentProtocol.AccessTokenHeaderName, options.RoomToken);
    }

    public long FrequencyHz { get { lock (_sync) return Icom7100Protocol.DecodeFrequency(Response(3, _frequency)).Hertz; } }
    public bool IsTransmitting { get { lock (_sync) return _txDuration > _clock.GetElapsedTime(_txStart); } }
    public ICivTransport Create(Icom7100Settings settings) => new Transport(this);
    public IAgentAudioSampler Create(string deviceId) => deviceId == AudioId
        ? new Sampler(this) : throw new InvalidOperationException("Учебная станция принимает только виртуальный аудиовход.");
    public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() =>
        AudioDisconnected ? [] : [new(AudioId, "Учебный эфир · PCM", AudioDeviceFlow.Input, true),
            new(OutputId, "Учебный эфир · USB-CW", AudioDeviceFlow.Output, true)];
    public IReadOnlyList<SerialPortDevice> Discover() => CatDisconnected ? [] : [new(PortId)];

    private static CivFrame Response(byte command, ReadOnlySpan<byte> data) => new(0xE0, 0x88, command, data);

    private async Task<CivFrame> ExchangeAsync(CivFrame request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (CatDisconnected) throw new IOException("Учебный CAT отключён сценарием проверки.");
        if (CatResponseDelayMilliseconds > 0)
            await Task.Delay(CatResponseDelayMilliseconds, cancellationToken).ConfigureAwait(false);
        byte[] data = request.Data.ToArray();
        bool x6100 = request.DestinationAddress == X6100Civ.DefaultRadioAddress;
        CivFrame Reply(byte command, ReadOnlySpan<byte> payload) =>
            new(request.SourceAddress, request.DestinationAddress, command, payload);
        if (request.Command == 0x1C && data is [0] && StallCatDuringTransmitStatus && IsTransmitting)
        {
            Task recovery;
            lock (_sync) recovery = _catRecovery.Task;
            await recovery.ConfigureAwait(false);
        }
        if (x6100 && request.Command == 0x1C && data is [0, 0])
        {
            await StopAsync(cancellationToken).ConfigureAwait(false);
            return Reply(0xFB, []);
        }
        if (!x6100 && request.Command == 0x17)
        {
            if (data is [0xFF]) await StopAsync(cancellationToken).ConfigureAwait(false);
            else
            {
                int wpm;
                lock (_sync)
                {
                    byte[] level = _levels[0x0C];
                    int value = level[0] * 100 + (level[1] >> 4) * 10 + (level[1] & 15);
                    wpm = (int)Math.Round(6 + value * 42d / 255);
                }
                float[] pcm = CwPcmGenerator.Generate(Encoding.ASCII.GetString(data), wpm);
                await SendSamplesAsync(FrequencyHz, pcm, cancellationToken).ConfigureAwait(false);
                lock (_sync)
                {
                    _txStart = _clock.GetTimestamp();
                    _txDuration = StuckTransmit ? TimeSpan.MaxValue : TimeSpan.FromSeconds(pcm.Length / (double)CwPcmGenerator.SampleRate);
                }
            }
            return Reply(0xFB, []);
        }
        lock (_sync)
        {
            switch (request.Command)
            {
                case 0x1D when x6100 && data is [0x19]: return Reply(0x1D, [0x19, 0x61, 0x00]);
                case 0x03: return Reply(3, _frequency);
                case 0x04: return Reply(4, _mode);
                case 0x05: _frequency = data; break;
                case 0x06: _mode = data; break;
                case 0x14 when data.Length == 1 && _levels.TryGetValue(data[0], out byte[]? level):
                    return Reply(0x14, [data[0], .. level]);
                case 0x14 when data.Length == 3: _levels[data[0]] = data[1..]; break;
                case 0x16 when !x6100 && data is [0x47]: return Reply(0x16, [0x47, _breakIn]);
                case 0x16 when !x6100 && data.Length == 2 && data[0] == 0x47: _breakIn = data[1]; break;
                case 0x1C when data is [0]: return Reply(0x1C, [0, IsTransmitting ? (byte)1 : (byte)0]);
                case 0x1C when x6100 && data is [0, 1]:
                    _txStart = _clock.GetTimestamp();
                    _txDuration = TimeSpan.MaxValue;
                    break;
                case 0x1A when x6100 && data is [0x06]: return Reply(0x1A, [0x06, .. _dataMode]);
                case 0x1A when x6100 && data is [0x06, <= 1, >= 1 and <= 3]: _dataMode = data[1..]; break;
                case 0x0F when x6100 && data is [0]: break;
                case 0x21 or 0x16 when x6100 && data is [var key] && _switches.TryGetValue((request.Command, key), out byte enabled):
                    return Reply(request.Command, [key, enabled]);
                case 0x21 or 0x16 when x6100 && data is [var subcommand, <= 1] && _switches.ContainsKey((request.Command, subcommand)):
                    _switches[(request.Command, subcommand)] = data[1];
                    break;
                default: return Reply(0xFA, []);
            }
        }
        return Reply(0xFB, []);
    }

    public IPreparedCwAudio Prepare(string endpointId, MorseKeyingPlan plan, int toneHz, int levelPercent)
    {
        if (endpointId != OutputId || AudioDisconnected)
            throw new IOException("Учебный USB-аудиовыход недоступен.");
        if (levelPercent is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(levelPercent));
        float[] pcm = CwPcmGenerator.Generate(plan, toneHz);
        for (int i = 0; i < pcm.Length; i++) pcm[i] *= levelPercent / 100f;
        return new UsbPlayback(this, pcm, toneHz);
    }

    private sealed class UsbPlayback(TrainingRadio radio, float[] pcm, int toneHz) : IPreparedCwAudio
    {
        public async Task PlayAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!radio.IsTransmitting || radio.AudioDisconnected)
                throw new IOException("Учебный X6100 не готов к передаче USB-CW.");
            await radio.SendSamplesAsync(radio.FrequencyHz + toneHz, pcm, token).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(pcm.Length / (double)CwPcmGenerator.SampleRate),
                radio._clock, token).ConfigureAwait(false);
            if (radio.AudioDisconnected) throw new IOException("Учебный USB-аудиовыход отключён.");
        }
        public void Dispose() { }
    }

    private async Task SendSamplesAsync(long frequency, float[] pcm, CancellationToken token)
    {
        TrainingTransmission transmission = new(_options.StationId, frequency, pcm);
        if (_ether is not null) _ether.Transmit(transmission);
        else
        {
            using HttpResponseMessage result = await _http.PostAsJsonAsync("/training/v1/transmissions", transmission, token).ConfigureAwait(false);
            result.EnsureSuccessStatusCode();
        }
    }

    private async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
            if (!StuckTransmit) _txDuration = TimeSpan.Zero;
        if (_ether is not null) _ether.Stop(_options.StationId);
        else
        {
            using HttpResponseMessage result = await _http.DeleteAsync("/training/v1/transmissions/" + Uri.EscapeDataString(_options.StationId), cancellationToken).ConfigureAwait(false);
            result.EnsureSuccessStatusCode();
        }
    }

    public void Dispose() => _http.Dispose();

    private void RecoverCat()
    {
        TaskCompletionSource previous;
        lock (_sync)
        {
            previous = _catRecovery;
            _catRecovery = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        previous.TrySetResult();
    }

    private sealed class Transport(TrainingRadio radio) : ICivTransport
    {
        public ValueTask OpenAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (radio.CatDisconnected) throw new IOException("Учебный CAT отключён.");
            return ValueTask.CompletedTask;
        }
        public async Task<CivFrame> ExchangeAsync(CivFrame request, Func<CivFrame, bool> responsePredicate,
            TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            using CancellationTokenSource deadline = new(timeout);
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, deadline.Token);
            CivFrame response;
            try
            {
                response = await radio.ExchangeAsync(request, linked.Token)
                    .WaitAsync(linked.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Учебный CAT не ответил за {timeout.TotalMilliseconds:0} мс.");
            }
            if (!responsePredicate(response)) throw new IOException("Учебный CAT отклонил команду.");
            return response;
        }
        public ValueTask RecoverAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            radio.RecoverCat();
            return ValueTask.CompletedTask;
        }
        public ValueTask DisposeAsync()
        {
            radio.RecoverCat();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Sampler(TrainingRadio radio) : IAgentAudioSampler
    {
        private readonly object _captureSync = new();
        private long _captureGeneration;
        public long? BufferGeneration { get { lock (_captureSync) return _captureGeneration; } }
        private long? _cursor;
        private TaskCompletionSource? _boundaryReady;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private TimeSpan _nextCapture;
        public Task StartAsync(TimeSpan warmupDuration, CancellationToken cancellationToken = default) =>
            DiscardBufferedAudioAsync(cancellationToken).AsTask();

        public async ValueTask DiscardBufferedAudioAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long generation;
            TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_captureSync)
            {
                DiscardBufferedAudio();
                generation = _captureGeneration;
                _boundaryReady = ready;
            }
            try
            {
                // Берём только позицию комнаты; старые отсчёты из ответа не воспроизводим.
                // Приём считается готовым после этой точки, а не после первого capture.
                // Ни UTC, ни часы другой машины для вычисления границы не используются.
                TrainingAudioBlock boundary = await ReadAsync(new(radio._options.StationId,
                    radio.FrequencyHz, null, 80), cancellationToken).ConfigureAwait(false);
                lock (_captureSync)
                    if (generation == _captureGeneration) _cursor = boundary.NextCursor;
                ready.TrySetResult();
            }
            catch (Exception exception)
            {
                ready.TrySetException(new IOException("Не подтверждена новая граница учебного аудиопотока.", exception));
                // Сохраняем исключение и для ожидающего capture, и для вызывающего resume.
                _ = ready.Task.Exception;
                throw;
            }
            finally
            {
                lock (_captureSync)
                    if (ReferenceEquals(_boundaryReady, ready)) _boundaryReady = null;
            }
        }
        public async Task<WasapiSampleBlock> CaptureAsync(TimeSpan duration, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                long captureGeneration;
                TimeSpan wait;
                Task? boundary;
                lock (_captureSync)
                {
                    captureGeneration = _captureGeneration;
                    boundary = _boundaryReady?.Task;
                    _nextCapture += duration;
                    wait = _nextCapture - _clock.Elapsed;
                }
                if (boundary is not null) await boundary.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                if (radio.AudioDisconnected) throw new IOException("Учебный аудиовход отключён.");
                TrainingAudioRequest request;
                lock (_captureSync)
                {
                    if (captureGeneration != _captureGeneration) continue;
                    request = new(radio._options.StationId, radio.FrequencyHz, _cursor,
                        Math.Clamp((int)(duration.TotalSeconds * CwPcmGenerator.SampleRate), 80, 1600));
                }
                TrainingAudioBlock block = await ReadAsync(request, cancellationToken).ConfigureAwait(false);
                lock (_captureSync)
                {
                    // Ответ, запрошенный до очистки/смены частоты, не попадает даже в звук.
                    if (captureGeneration != _captureGeneration) continue;
                    _cursor = block.NextCursor;
                }
                return new(CwPcmGenerator.SampleRate, 1, block.Samples, block.Discontinuity, captureGeneration);
            }
        }
        public void DiscardBufferedAudio()
        {
            lock (_captureSync)
            {
                _cursor = null;
                _boundaryReady?.TrySetResult();
                _boundaryReady = null;
                _nextCapture = _clock.Elapsed;
                _captureGeneration++;
            }
        }
        private async Task<TrainingAudioBlock> ReadAsync(TrainingAudioRequest request, CancellationToken cancellationToken)
        {
            if (radio._ether is not null) return radio._ether.Receive(request);
            try
            {
                using HttpResponseMessage result = await radio._http.PostAsJsonAsync("/training/v1/audio", request, cancellationToken).ConfigureAwait(false);
                result.EnsureSuccessStatusCode();
                return await result.Content.ReadFromJsonAsync<TrainingAudioBlock>(cancellationToken).ConfigureAwait(false)
                    ?? throw new IOException("Учебный эфир не вернул аудиоданные.");
            }
            catch (Exception exception) when (exception is HttpRequestException ||
                exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new IOException("Учебная комната недоступна.", exception);
            }
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
