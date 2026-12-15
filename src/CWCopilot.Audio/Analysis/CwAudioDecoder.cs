using CWCopilot.Audio.Signal;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Audio.Analysis;

public static class CwAudioDecoder
{
    private static readonly TimeSpan EnvelopeFrameDuration = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan MaximumGlitchDuration = TimeSpan.FromMilliseconds(10);

    public static CwAudioDecodeResult Decode(
        ReadOnlySpan<float> interleavedSamples,
        int sampleRate,
        int channels,
        double? targetToneFrequency = null)
    {
        CwToneAnalysisResult toneAnalysis = CwToneAnalyzer.Analyze(
            interleavedSamples,
            sampleRate,
            channels,
            targetToneFrequency: targetToneFrequency);
        if (!toneAnalysis.HasStableTone)
        {
            return EmptyResult(toneAnalysis);
        }

        float[] mono = DownmixToMono(interleavedSamples, channels);
        double[] envelope = ExtractEnvelope(
            mono,
            sampleRate,
            toneAnalysis.DominantFrequency);
        if (envelope.Length == 0)
        {
            return EmptyResult(toneAnalysis);
        }

        return DecodeEnvelope(envelope, toneAnalysis);
    }

    internal static CwAudioDecodeResult DecodeEnvelope(double[] envelope, CwToneAnalysisResult toneAnalysis)
    {
        if (envelope.Length == 0) return EmptyResult(toneAnalysis);
        double noiseLevel = Percentile(envelope, 0.2);
        double signalLevel = Percentile(envelope, 0.9);
        double contrastDb = ToAmplitudeRatioDb(signalLevel, noiseLevel);
        if (contrastDb < 6)
        {
            return EmptyResult(toneAnalysis, contrastDb);
        }

        double offThreshold = noiseLevel + ((signalLevel - noiseLevel) * 0.35);
        double onThreshold = noiseLevel + ((signalLevel - noiseLevel) * 0.55);
        List<MorseKeyingEvent> events = BuildKeyingEvents(
            envelope,
            offThreshold,
            onThreshold,
            EnvelopeFrameDuration,
            noiseLevel,
            signalLevel);
        MergeGlitches(events, MaximumGlitchDuration);

        TimeSpan? unitDuration = EstimateUnitDuration(events);
        if (unitDuration is null)
        {
            return EmptyResult(toneAnalysis, contrastDb, events);
        }

        string text = MorseTimingDecoder.Decode(events, unitDuration.Value);
        double wordsPerMinute = 1.2 / unitDuration.Value.TotalSeconds;
        int known = text.Count(character => character != '?' && !char.IsWhiteSpace(character));
        int count = text.Count(character => !char.IsWhiteSpace(character));
        double confidence = count == 0 ? 0 : known / (double)count * Math.Clamp((toneAnalysis.DominantToneSnrDb - 4) / 16, 0, 1);
        if (toneAnalysis.HasCompetingTone) confidence = Math.Min(confidence, 0.35);
        double[] significant = envelope.Where(value => value > Math.Max(noiseLevel * 4, signalLevel * 0.1)).ToArray();
        if (significant.Length > 10 && Percentile(significant, 0.9) / Math.Max(0.000001, Percentile(significant, 0.2)) > 4)
            confidence = Math.Min(confidence, 0.6);
        return new CwAudioDecodeResult(
            HasCwSignal: text.Length > 0,
            text,
            toneAnalysis.DominantFrequency,
            wordsPerMinute,
            contrastDb,
            events,
            toneAnalysis,
            Confidence: confidence);
    }

    private static CwAudioDecodeResult EmptyResult(
        CwToneAnalysisResult toneAnalysis,
        double envelopeContrastDb = 0,
        IReadOnlyList<MorseKeyingEvent>? events = null) =>
        new(
            HasCwSignal: false,
            Text: string.Empty,
            toneAnalysis.DominantFrequency,
            WordsPerMinute: 0,
            envelopeContrastDb,
            events ?? [],
            toneAnalysis);

    private static float[] DownmixToMono(ReadOnlySpan<float> samples, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        int completeSamples = samples.Length - (samples.Length % channels);
        float[] mono = new float[completeSamples / channels];
        for (int frame = 0; frame < mono.Length; frame++)
        {
            double sum = 0;
            for (int channel = 0; channel < channels; channel++)
            {
                sum += samples[(frame * channels) + channel];
            }

            mono[frame] = (float)(sum / channels);
        }

        return mono;
    }

    private static double[] ExtractEnvelope(
        ReadOnlySpan<float> samples,
        int sampleRate,
        double toneFrequency)
    {
        int frameLength = Math.Max(1, (int)Math.Round(
            EnvelopeFrameDuration.TotalSeconds * sampleRate));
        int frameCount = samples.Length / frameLength;
        double[] envelope = new double[frameCount];
        float[] windowed = new float[frameLength];
        for (int frame = 0; frame < frameCount; frame++)
        {
            ReadOnlySpan<float> source = samples.Slice(frame * frameLength, frameLength);
            double mean = 0;
            foreach (float sample in source)
            {
                mean += sample;
            }

            mean /= source.Length;
            for (int index = 0; index < source.Length; index++)
            {
                double window = 0.5 - (0.5 * Math.Cos(2 * Math.PI * index / (source.Length - 1)));
                windowed[index] = (float)((source[index] - mean) * window);
            }

            envelope[frame] = GoertzelToneDetector.MeasureAmplitude(
                windowed,
                sampleRate,
                toneFrequency);
        }

        return envelope;
    }

    private static List<MorseKeyingEvent> BuildKeyingEvents(
        double[] envelope,
        double offThreshold,
        double onThreshold,
        TimeSpan frameDuration,
        double noiseLevel,
        double signalLevel)
    {
        List<MorseKeyingEvent> result = [];
        bool keyDown = envelope[0] >= onThreshold;
        int runFrames = 0;
        for (int index = 0; index < envelope.Length; index++)
        {
            double amplitude = envelope[index];
            // Скользящий уровень учитывает медленные QSB-провалы без потери коротких точек.
            // Нижняя граница не даёт тишине и слабой утечке соседнего тона стать «сигналом».
            double localPeak = signalLevel * 0.1;
            for (int nearby = Math.Max(0, index - 10); nearby <= Math.Min(envelope.Length - 1, index + 10); nearby++)
                localPeak = Math.Max(localPeak, envelope[nearby]);
            offThreshold = Math.Max(noiseLevel * 2, noiseLevel + Math.Max(0, localPeak - noiseLevel) * 0.35);
            onThreshold = Math.Max(noiseLevel * 3, noiseLevel + Math.Max(0, localPeak - noiseLevel) * 0.55);
            bool nextState = keyDown
                ? amplitude >= offThreshold
                : amplitude >= onThreshold;
            if (nextState == keyDown)
            {
                runFrames++;
                continue;
            }

            result.Add(new MorseKeyingEvent(keyDown, frameDuration * runFrames));
            keyDown = nextState;
            runFrames = 1;
        }

        if (runFrames > 0)
        {
            result.Add(new MorseKeyingEvent(keyDown, frameDuration * runFrames));
        }

        return result;
    }

    private static void MergeGlitches(List<MorseKeyingEvent> events, TimeSpan maximumDuration)
    {
        bool changed;
        do
        {
            changed = false;
            for (int index = 1; index < events.Count - 1; index++)
            {
                if (events[index].Duration > maximumDuration ||
                    events[index - 1].IsKeyDown != events[index + 1].IsKeyDown)
                {
                    continue;
                }

                TimeSpan mergedDuration =
                    events[index - 1].Duration +
                    events[index].Duration +
                    events[index + 1].Duration;
                events[index - 1] = events[index - 1] with { Duration = mergedDuration };
                events.RemoveAt(index + 1);
                events.RemoveAt(index);
                changed = true;
                break;
            }
        }
        while (changed);
    }

    private static TimeSpan? EstimateUnitDuration(IReadOnlyList<MorseKeyingEvent> events)
    {
        double[] keyDownDurations = events
            .Where(static keyingEvent => keyingEvent.IsKeyDown)
            .Select(static keyingEvent => keyingEvent.Duration.TotalSeconds)
            .Where(static duration => duration >= 0.02)
            .Order()
            .ToArray();
        if (keyDownDurations.Length == 0)
        {
            return null;
        }

        double shortestCenter = keyDownDurations[0];
        double longestCenter = keyDownDurations[^1];
        if (longestCenter / shortestCenter >= 1.8)
        {
            for (int iteration = 0; iteration < 10; iteration++)
            {
                double boundary = (shortestCenter + longestCenter) / 2;
                double[] shortCluster = keyDownDurations
                    .Where(duration => duration <= boundary)
                    .ToArray();
                double[] longCluster = keyDownDurations
                    .Where(duration => duration > boundary)
                    .ToArray();
                if (shortCluster.Length == 0 || longCluster.Length == 0)
                {
                    break;
                }

                shortestCenter = shortCluster.Average();
                longestCenter = longCluster.Average();
            }
        }

        double unitSeconds = shortestCenter;
        if (longestCenter / shortestCenter is >= 2 and <= 4.5)
        {
            // Порог огибающей одинаково сдвигает фронты точки и тире. Разность
            // их длительностей (3u − u) убирает этот сдвиг, в том числе сетку 10 мс.
            // Оценка только по точкам превращала ровные 24 WPM в 30 WPM.
            unitSeconds = (longestCenter - shortestCenter) / 2;
        }
        if (unitSeconds is < 0.02 or > 0.24)
        {
            return null;
        }

        return TimeSpan.FromSeconds(unitSeconds);
    }

    private static double Percentile(double[] values, double percentile)
    {
        double[] sorted = values.Order().ToArray();
        int index = (int)Math.Round((sorted.Length - 1) * percentile);
        return sorted[index];
    }

    private static double ToAmplitudeRatioDb(double signal, double noise) =>
        noise <= 0
            ? signal > 0 ? double.PositiveInfinity : 0
            : 20 * Math.Log10(signal / noise);
}
