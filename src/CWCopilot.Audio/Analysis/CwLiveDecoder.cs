using CWCopilot.Audio.Signal;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Audio.Analysis;

/// <summary>Предварительный приём: не выдаёт команды или завершённые реплики роботу.</summary>
public sealed class CwLiveDecoder(int sampleRate, int channels)
{
    private sealed class Signal(double frequency)
    {
        public double Frequency { get; set; } = frequency;
        public double Peak { get; set; }
        public long LastActiveFrame { get; set; }
        public List<double> Envelope { get; } = [];
        public List<float> Trace { get; } = new(10);
        public CwAudioDecodeResult? Decoded { get; set; }
        public double Snr { get; set; }
        public bool HasCompetingTone { get; set; }
    }

    private readonly List<Signal> _signals = [];
    private readonly List<float> _pending = [];
    private long _frame;
    private Signal? _selected;
    private double? _requestedFrequency;

    public CwLiveReception Push(ReadOnlySpan<float> samples, double? selectedFrequency = null,
        bool trackTone = true, int maximumSignals = 3)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        if (samples.Length % channels != 0) throw new ArgumentException("Неполный аудиокадр.", nameof(samples));
        if (maximumSignals is < 1 or > 4 || selectedFrequency is double frequency &&
            (!double.IsFinite(frequency) || frequency is < 300 or > 1200))
            throw new ArgumentOutOfRangeException(nameof(selectedFrequency));
        if (_requestedFrequency != selectedFrequency)
        {
            _requestedFrequency = selectedFrequency;
            _selected = null;
        }
        for (int index = 0; index < samples.Length; index += channels)
        {
            double value = 0;
            for (int channel = 0; channel < channels; channel++) value += samples[index + channel];
            _pending.Add((float)(value / channels));
        }
        foreach (Signal signal in _signals) signal.Trace.Clear();
        int blockLength = Math.Max(10, sampleRate / 10);
        while (_pending.Count >= blockLength)
        {
            float[] block = _pending.GetRange(0, blockLength).ToArray();
            _pending.RemoveRange(0, blockLength);
            Process(block, selectedFrequency, trackTone, maximumSignals);
        }
        return new CwLiveReception(_selected?.Frequency ?? selectedFrequency,
            _signals.Select(signal => ToPreview(signal, signal == _selected)).ToArray());
    }

    private void Process(float[] block, double? requested, bool tracking, int maximumSignals)
    {
        float[] window = Window(block);
        double[] powers = Enumerable.Range(0, 91)
            .Select(index => GoertzelToneDetector.MeasureAmplitude(window, sampleRate, 300 + index * 10)).ToArray();
        double noise = Math.Max(0.00001, powers.Order().ElementAt(powers.Length / 2));
        List<int> candidates = Enumerable.Range(0, powers.Length)
            .Where(index => (index == 0 || powers[index] >= powers[index - 1]) &&
                (index + 1 == powers.Length || powers[index] >= powers[index + 1]) &&
                powers[index] > Math.Max(0.00015, noise * 4))
            .OrderByDescending(index => powers[index]).ToList();
        _signals.RemoveAll(signal => _frame - signal.LastActiveFrame > 1200 && signal != _selected);
        if (requested is double selected && _selected is null)
        {
            _selected = _signals.MinBy(signal => Math.Abs(signal.Frequency - selected));
            if (_selected is null || Math.Abs(_selected.Frequency - selected) > 70)
            {
                _selected = new Signal(selected);
                _signals.Insert(0, _selected);
            }
        }
        HashSet<Signal> matched = [];
        foreach (int candidate in candidates)
        {
            double frequency = 300 + candidate * 10;
            Signal? existing = _signals.MinBy(signal => Math.Abs(signal.Frequency - frequency));
            if (existing is not null && Math.Abs(existing.Frequency - frequency) < 130)
            {
                // Первым идёт самый сильный пик. Более слабый сосед не должен тянуть
                // тот же трек обратно, а старый шумовой пик — удерживать автозахват.
                if (!matched.Add(existing)) continue;
                if (requested is null && powers[candidate] > existing.Peak * 2 &&
                    Math.Abs(existing.Frequency - frequency) > 20)
                {
                    existing.Frequency = frequency;
                    existing.Envelope.Clear();
                    existing.Decoded = null;
                    existing.Peak = 0;
                }
                if (tracking && Math.Abs(existing.Frequency - frequency) <= 50)
                    existing.Frequency += (frequency - existing.Frequency) * 0.2;
                continue;
            }
            if (_signals.Count >= maximumSignals)
            {
                Signal? weakest = _signals.Where(signal => requested is null || signal != _selected)
                    .MinBy(signal => signal.Peak);
                if (weakest is not null && !matched.Contains(weakest) &&
                    (powers[candidate] > weakest.Peak * 2 || _frame - weakest.LastActiveFrame > 220))
                {
                    _signals.Remove(weakest);
                    if (_selected == weakest) _selected = null;
                }
            }
            if (_signals.Count < maximumSignals)
            {
                Signal created = new(frequency);
                _signals.Add(created);
                matched.Add(created);
            }
        }
        while (_signals.Count > maximumSignals)
            _signals.Remove(_signals.Where(signal => signal != _selected).MinBy(signal => signal.LastActiveFrame)!);

        int frameLength = Math.Max(1, sampleRate / 100);
        foreach (Signal signal in _signals)
        {
            bool hasTone = candidates.Any(index => Math.Abs(300 + index * 10 - signal.Frequency) <= 40);
            signal.HasCompetingTone = candidates.Any(index =>
                Math.Abs(300 + index * 10 - signal.Frequency) is >= 40 and < 130 &&
                powers[index] > Math.Max(0.00015, signal.Peak * 0.25));
            signal.Snr = Math.Clamp(20 * Math.Log10(Math.Max(signal.Peak, 0.00001) / noise), 0, 80);
            int firstSample = signal.Envelope.Count;
            for (int offset = 0; offset + frameLength <= block.Length; offset += frameLength)
            {
                float[] frame = Window(block.AsSpan(offset, frameLength));
                double amplitude = GoertzelToneDetector.MeasureAmplitude(frame, sampleRate, signal.Frequency);
                signal.Peak = Math.Max(amplitude, signal.Peak * 0.999);
                if (hasTone && amplitude > Math.Max(noise * 3, signal.Peak * 0.28))
                    signal.LastActiveFrame = _frame + offset / frameLength;
                signal.Envelope.Add(amplitude);
            }
            // График получает каждый новый отсчёт, в том числе в паузах после сброса текста.
            double scale = Math.Max(0.00001, signal.Peak);
            for (int index = firstSample; index < signal.Envelope.Count; index++)
                signal.Trace.Add((float)Math.Clamp(signal.Envelope[index] / scale, 0, 1));
            // Предварительный текст ограничен последней репликой; до 60 с, как и конечный декодер.
            if (_frame - signal.LastActiveFrame > 220 || signal.Envelope.Count > 6000)
            {
                signal.Envelope.Clear();
                signal.Peak = 0;
                signal.Decoded = null;
            }
            else if (signal.Envelope.Count >= 20)
            {
                CwToneAnalysisResult analysis = new(sampleRate, channels,
                    TimeSpan.FromMilliseconds(signal.Envelope.Count * 10), new(0, 0, 0, 0),
                    signal.Frequency, signal.Snr, 1, signal.Snr >= 6);
                signal.Decoded = CwAudioDecoder.DecodeEnvelope(signal.Envelope.ToArray(), analysis);
            }
        }
        _frame += block.Length / frameLength;
        if (requested is null)
        {
            Signal? strongestActive = _signals.Where(signal => _frame - signal.LastActiveFrame < 20)
                .MaxBy(signal => signal.Peak);
            if (_selected is null || _frame - _selected.LastActiveFrame > 220 ||
                strongestActive is not null && strongestActive.Peak > _selected.Peak * 2)
                _selected = strongestActive ?? _signals.MaxBy(signal => signal.Peak);
        }
    }

    private CwLiveSignal ToPreview(Signal signal, bool selected)
    {
        CwAudioDecodeResult? result = signal.Decoded;
        double unit = result?.WordsPerMinute is > 0 ? 1.2 / result.WordsPerMinute : 0.06;
        string morse = result is null ? string.Empty : string.Join(' ', result.KeyingEvents
            .TakeLast(80).Select(item => item.IsKeyDown
                ? item.Duration.TotalSeconds < unit * 2 ? "·" : "−"
                : item.Duration.TotalSeconds >= unit * 5 ? "/" : string.Empty).Where(item => item.Length > 0));
        double known = result?.Text.Count(character => character != '?' && !char.IsWhiteSpace(character)) ?? 0;
        double total = result?.Text.Count(character => !char.IsWhiteSpace(character)) ?? 0;
        double confidence = total == 0 ? 0 : Math.Clamp((signal.Snr - 4) / 20, 0, 1) * known / total;
        confidence = Math.Min(confidence, result?.Confidence ?? 0);
        if (signal.HasCompetingTone) confidence = Math.Min(confidence, 0.35);
        return new(signal.Frequency, result?.Text ?? string.Empty, morse, confidence,
            signal.Envelope.Count > 0 && signal.Envelope[^1] > signal.Peak * 0.35 && _frame - signal.LastActiveFrame < 12,
            selected, result?.WordsPerMinute ?? 0,
            signal.Trace.ToArray());
    }

    private static float[] Window(ReadOnlySpan<float> source)
    {
        float[] result = new float[source.Length];
        for (int index = 0; index < source.Length; index++)
            result[index] = source[index] * (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * index / Math.Max(1, source.Length - 1)));
        return result;
    }
}

public sealed record CwLiveReception(double? SelectedToneFrequencyHz, IReadOnlyList<CwLiveSignal> Signals);
public sealed record CwLiveSignal(double ToneFrequencyHz, string Text, string Morse, double Confidence,
    bool IsKeyDown, bool IsSelected, double WordsPerMinute, float[] Envelope);
