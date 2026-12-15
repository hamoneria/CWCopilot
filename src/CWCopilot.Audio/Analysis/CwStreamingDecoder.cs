using CWCopilot.Audio.Signal;

namespace CWCopilot.Audio.Analysis;

public sealed class CwStreamingDecoder
{
    private readonly int _sampleRate;
    private readonly int _channels;
    private readonly int _windowFrames;
    private readonly int _stepFrames;
    private readonly int _minimumTailFrames;
    private readonly List<float> _buffer = [];
    private long _windowStartFrame;
    private CwAudioDecodeResult? _pending;
    private bool _completed;
    private int _windowsAnalyzed;
    private int _stableToneWindows;
    private int _keyedEnvelopeWindows;
    private int _decodedCandidateWindows;
    private double _maximumToneSnrDb;
    private double _maximumStableToneFraction;
    private double _maximumEnvelopeContrastDb;
    private readonly bool _emitOnSilence;
    private double _peakEnvelope;
    private int _quietFrames;
    private bool _hasLiveSignal;
    private bool _discardUntilQuiet;
    public int DiscardedLongMessages { get; private set; }
    public double? TargetToneFrequency { get; set; }
    public bool MessageMayBeIncomplete { get; private set; }

    public void MarkDiscontinuity()
    {
        ObjectDisposedException.ThrowIf(_completed, this);
        _buffer.Clear(); _pending = null; _quietFrames = 0;
        _hasLiveSignal = false; _peakEnvelope = 0;
        MessageMayBeIncomplete = true;
    }

    public CwStreamingDecoder(
        int sampleRate,
        int channels,
        CwStreamingDecoderOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        options ??= new CwStreamingDecoderOptions();
        _emitOnSilence = options.EmitOnSilence;
        ValidateOptions(options);

        _sampleRate = sampleRate;
        _channels = channels;
        _windowFrames = ToFrames(options.WindowDuration, sampleRate);
        _stepFrames = ToFrames(options.WindowStep, sampleRate);
        _minimumTailFrames = ToFrames(options.MinimumTailDuration, sampleRate);
        WindowDuration = options.WindowDuration;
    }

    public TimeSpan WindowDuration { get; }

    public CwStreamingDecoderStatistics Statistics => new(
        _windowsAnalyzed,
        _stableToneWindows,
        _keyedEnvelopeWindows,
        _decodedCandidateWindows,
        _maximumToneSnrDb,
        _maximumStableToneFraction,
        _maximumEnvelopeContrastDb);

    public IReadOnlyList<CwAudioDecodeResult> Push(ReadOnlySpan<float> interleavedSamples)
    {
        ObjectDisposedException.ThrowIf(_completed, this);
        if (interleavedSamples.Length % _channels != 0)
        {
            throw new ArgumentException(
                "The sample block must contain complete interleaved frames.",
                nameof(interleavedSamples));
        }

        if (_emitOnSilence) return PushLive(interleavedSamples);
        _buffer.AddRange(interleavedSamples);
        List<CwAudioDecodeResult> emitted = [];
        int windowSamples = checked(_windowFrames * _channels);
        int stepSamples = checked(_stepFrames * _channels);
        while (_buffer.Count >= windowSamples)
        {
            float[] window = new float[windowSamples];
            _buffer.CopyTo(0, window, 0, windowSamples);
            ProcessWindow(window, _windowStartFrame, emitted);
            _buffer.RemoveRange(0, stepSamples);
            _windowStartFrame += _stepFrames;
        }

        return emitted;
    }

    public IReadOnlyList<CwAudioDecodeResult> Complete()
    {
        ObjectDisposedException.ThrowIf(_completed, this);
        _completed = true;
        List<CwAudioDecodeResult> emitted = [];
        int tailFrames = _buffer.Count / _channels;
        if (!_discardUntilQuiet && tailFrames >= (_emitOnSilence ? _sampleRate / 5 : _minimumTailFrames))
        {
            ProcessWindow(_buffer.ToArray(), _windowStartFrame, emitted);
        }

        EmitPending(emitted);
        _buffer.Clear();
        return emitted;
    }

    private List<CwAudioDecodeResult> PushLive(ReadOnlySpan<float> samples)
    {
        List<CwAudioDecodeResult> emitted = [];
        int frameLength = Math.Max(1, _sampleRate / 100) * _channels;
        for (int start = 0; start < samples.Length; start += frameLength)
        {
            ReadOnlySpan<float> frame = samples.Slice(start, Math.Min(frameLength, samples.Length - start));
            double energy = 0;
            foreach (float value in frame) energy += value * (double)value;
            double rms = Math.Sqrt(energy / frame.Length);
            if (TargetToneFrequency is double frequency)
            {
                float[] mono = new float[frame.Length / _channels];
                for (int index = 0; index < mono.Length; index++)
                {
                    for (int channel = 0; channel < _channels; channel++)
                        mono[index] += frame[index * _channels + channel] / _channels;
                    mono[index] *= (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * index / Math.Max(1, mono.Length - 1)));
                }
                rms = GoertzelToneDetector.MeasureAmplitude(mono, _sampleRate, frequency);
            }
            if ((TargetToneFrequency is null || !_hasLiveSignal) &&
                rms > Math.Max(0.0001, _peakEnvelope * 3) && _buffer.Count > _sampleRate * _channels)
            {
                int remove = _buffer.Count - _sampleRate * _channels / 5;
                _buffer.RemoveRange(0, remove);
                _windowStartFrame += remove / _channels;
            }
            _peakEnvelope = Math.Max(rms, _peakEnvelope * 0.999);
            bool quiet = rms < Math.Max(0.0001, _peakEnvelope * 0.22);
            int frames = frame.Length / _channels;
            _quietFrames = quiet ? _quietFrames + frames : 0;
            if (!quiet && rms > 0.0001) _hasLiveSignal = true;
            _buffer.AddRange(frame);
            // На 6 WPM межсловная пауза длится 1,4 с и ещё не означает конец реплики.
            if ((_hasLiveSignal || MessageMayBeIncomplete) && _quietFrames >= _sampleRate * 1.8)
            {
                if (!_discardUntilQuiet)
                {
                    ProcessWindow(_buffer.ToArray(), _windowStartFrame, emitted);
                    EmitPending(emitted);
                }
                _windowStartFrame += _buffer.Count / _channels;
                _buffer.Clear();
                _hasLiveSignal = false;
                _quietFrames = 0;
                _discardUntilQuiet = false;
                MessageMayBeIncomplete = false;
            }
            else if (_buffer.Count >= _sampleRate * _channels * 60)
            {
                // Ограничение памяти не является концом передачи корреспондента.
                // Не отправляем усечённый вызов роботу и не начинаем новую реплику с её середины.
                _discardUntilQuiet = true;
                DiscardedLongMessages++;
                _windowStartFrame += _buffer.Count / _channels;
                _buffer.Clear();
            }
            else if (_discardUntilQuiet && _buffer.Count > _sampleRate * _channels / 5)
            {
                _windowStartFrame += _buffer.Count / _channels;
                _buffer.Clear();
            }
            else if (!_hasLiveSignal && _buffer.Count > _sampleRate * _channels)
            {
                int remove = _buffer.Count - _sampleRate * _channels / 5;
                _buffer.RemoveRange(0, remove);
                _windowStartFrame += remove / _channels;
            }
        }
        return emitted;
    }

    private void ProcessWindow(
        float[] samples,
        long startFrame,
        List<CwAudioDecodeResult> emitted)
    {
        TimeSpan startOffset = TimeSpan.FromSeconds(startFrame / (double)_sampleRate);
        if (_pending is not null && startOffset >= _pending.StartOffset + WindowDuration)
        {
            EmitPending(emitted);
        }

        CwAudioDecodeResult result = CwAudioDecoder.Decode(samples, _sampleRate, _channels, TargetToneFrequency);
        _windowsAnalyzed++;
        if (result.ToneAnalysis.HasStableTone)
        {
            _stableToneWindows++;
        }

        if (result.EnvelopeContrastDb >= 6)
        {
            _keyedEnvelopeWindows++;
        }

        if (result.HasCwSignal)
        {
            _decodedCandidateWindows++;
        }

        _maximumToneSnrDb = Math.Max(_maximumToneSnrDb, result.ToneAnalysis.DominantToneSnrDb);
        _maximumStableToneFraction = Math.Max(
            _maximumStableToneFraction,
            result.ToneAnalysis.StableToneFrameFraction);
        _maximumEnvelopeContrastDb = Math.Max(
            _maximumEnvelopeContrastDb,
            result.EnvelopeContrastDb);
        if (!result.HasCwSignal)
        {
            return;
        }

        result = result with
        {
            StartOffset = startOffset,
            Confidence = MessageMayBeIncomplete ? Math.Min(0.49, result.Confidence) : result.Confidence
        };
        if (_pending is null || Score(result) > Score(_pending))
        {
            _pending = result;
        }
    }

    private void EmitPending(List<CwAudioDecodeResult> emitted)
    {
        if (_pending is null)
        {
            return;
        }

        emitted.Add(_pending);
        _pending = null;
    }

    private static int Score(CwAudioDecodeResult result)
    {
        int known = result.Text.Count(static character =>
            character != '?' && !char.IsWhiteSpace(character));
        int unknown = result.Text.Count(static character => character == '?');
        return (known * 100) - (unknown * 30) + result.Text.Length;
    }

    private static int ToFrames(TimeSpan duration, int sampleRate) =>
        checked((int)Math.Round(duration.TotalSeconds * sampleRate));

    private static void ValidateOptions(CwStreamingDecoderOptions options)
    {
        if (options.WindowDuration <= TimeSpan.Zero ||
            options.WindowStep <= TimeSpan.Zero ||
            options.WindowStep > options.WindowDuration ||
            options.MinimumTailDuration <= TimeSpan.Zero ||
            options.MinimumTailDuration > options.WindowDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
    }
}
