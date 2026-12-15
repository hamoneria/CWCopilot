using CWCopilot.Audio.Analysis;

namespace CWCopilot.UnitTests;

public sealed class CwLiveDecoderTests
{
    private static readonly int[] SpeedChanges = [12, 35, 20];
    [Fact]
    public void DisplaysCharactersWhileTransmissionIsStillInProgress()
    {
        float[] samples = IndependentPcm("-.-. --.- / -.. . / -..- -..- ----- - . ... - / -.-", 700);
        CwLiveDecoder live = new(8000, 1);
        CwStreamingDecoder final = new(8000, 1, new() { EmitOnSilence = true }) { TargetToneFrequency = 700 };
        bool sawPrefix = false;
        List<CwAudioDecodeResult> completed = [];
        for (int start = 0; start < samples.Length; start += 800)
        {
            ReadOnlySpan<float> block = samples.AsSpan(start, Math.Min(800, samples.Length - start));
            CwLiveReception reception = live.Push(block, 700);
            sawPrefix |= start < samples.Length / 2 && reception.Signals.Any(signal => signal.Text.StartsWith("CQ", StringComparison.Ordinal));
            completed.AddRange(final.Push(block));
        }
        Assert.True(sawPrefix);
        Assert.Empty(completed);
        completed.AddRange(final.Push(new float[16000]));
        Assert.Equal("CQ DE XX0TEST K", Assert.Single(completed).Text);
        Assert.InRange(completed[0].WordsPerMinute, 18, 22);
    }

    [Fact]
    public void FinalDecoderMeasuresNewSpeedWhenCorrespondentChangesIt()
    {
        CwStreamingDecoder decoder = new(8000, 1, new() { EmitOnSilence = true }) { TargetToneFrequency = 700 };
        foreach (int speed in SpeedChanges)
        {
            float[] samples = IndependentPcm("-.-. --.- / -.. . / -..- -..- ----- - . ... - / -.-", 700,
                wordsPerMinute: speed);
            List<CwAudioDecodeResult> completed = [];
            for (int start = 0; start < samples.Length; start += 800)
                completed.AddRange(decoder.Push(samples.AsSpan(start, Math.Min(800, samples.Length - start))));
            completed.AddRange(decoder.Push(new float[16000]));
            CwAudioDecodeResult result = Assert.Single(completed);
            Assert.Equal("CQ DE XX0TEST K", result.Text);
            Assert.InRange(result.WordsPerMinute, speed * 0.9, speed * 1.1);
        }
    }

    [Fact]
    public void SeparatesTwoIndependentSignalsAndHonorsWeakerSelectedTone()
    {
        float[] strong = IndependentPcm("-.-. --.- / -.. . / -..- -..- ----- - . ... - / -.-", 520, amplitude: 0.5);
        float[] weak = IndependentPcm("-..- -..- .---- - . ... - / -.-", 940, amplitude: 0.16);
        float[] mixed = new float[Math.Max(strong.Length, weak.Length) + 16000];
        for (int index = 0; index < mixed.Length; index++)
            mixed[index] = (index < strong.Length ? strong[index] : 0) + (index < weak.Length ? weak[index] : 0);
        CwLiveDecoder live = new(8000, 1);
        CwStreamingDecoder final = new(8000, 1, new() { EmitOnSilence = true }) { TargetToneFrequency = 940 };
        bool sawBoth = false;
        List<CwAudioDecodeResult> completed = [];
        for (int start = 0; start < mixed.Length; start += 800)
        {
            ReadOnlySpan<float> block = mixed.AsSpan(start, Math.Min(800, mixed.Length - start));
            CwLiveReception reception = live.Push(block, 940);
            sawBoth |= reception.Signals.Count(signal => signal.Text.Length >= 2 && signal.Confidence >= 0.5) >= 2;
            Assert.InRange(reception.SelectedToneFrequencyHz!.Value, 910, 970);
            completed.AddRange(final.Push(block));
        }
        Assert.True(sawBoth);
        Assert.Contains(completed, result => result.Text == "XX1TEST K");
        Assert.DoesNotContain(completed, result => result.Text.Contains("XX0TEST", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0.12, 1.0, 0.008)]
    [InlineData(0.20, 2.0, 0.004)]
    public void TracksDriftAndShowsReadableTextWithUnevenKeyAndNoise(double jitter, double drift, double noise)
    {
        float[] samples = IndependentPcm("-.-. --.- / -.. . / -..- -..- ----- - . ... - / -.-", 700,
            jitter: jitter, drift: drift, noise: noise);
        CwLiveDecoder live = new(8000, 1);
        List<CwLiveSignal> observations = [];
        for (int start = 0; start < samples.Length; start += 317)
        {
            CwLiveReception reception = live.Push(samples.AsSpan(start, Math.Min(317, samples.Length - start)), 700);
            observations.AddRange(reception.Signals.Where(signal => signal.IsSelected));
        }
        Assert.Contains(observations, signal => signal.Text.Contains("XX0TEST", StringComparison.Ordinal) && signal.Confidence > 0.5);
        Assert.True(observations[^1].ToneFrequencyHz > observations[0].ToneFrequencyHz + 5);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LiveTraceKeepsMeasuringAfterLongPauseWithoutReplayingOldSamples(bool automatic)
    {
        CwLiveDecoder live = new(8000, 1);
        double? tone = automatic ? null : 700;
        float[] burst = IndependentPcm("-", 700);
        CwLiveSignal Selected(float[] pcm) =>
            Assert.Single(live.Push(pcm, tone).Signals, signal => signal.IsSelected);
        Assert.Contains(Selected(burst[800..1600]).Envelope, value => value > 0.5);
        for (int block = 0; block < 60; block++)
        {
            CwLiveSignal quiet = Selected(new float[800]);
            Assert.Equal(10, quiet.Envelope.Length);
            Assert.All(quiet.Envelope, value => Assert.Equal(0f, value));
            if (block > 30) Assert.Empty(quiet.Text);
        }
        Assert.Empty(Selected(burst[800..1200]).Envelope);
        Assert.Contains(Selected(burst[1200..1600]).Envelope, value => value > 0.5);
        Assert.Equal(20, Selected(new float[1600]).Envelope.Length);
    }

    [Fact]
    public void SilenceAndBroadbandNoiseDoNotProduceConfidentText()
    {
        CwLiveDecoder live = new(8000, 1);
        Random random = new(1091);
        for (int block = 0; block < 100; block++)
        {
            float[] samples = Enumerable.Range(0, 800).Select(_ => (float)((random.NextDouble() - 0.5) * 0.02)).ToArray();
            CwLiveReception reception = live.Push(samples);
            Assert.DoesNotContain(reception.Signals, signal => signal.Confidence >= 0.5 && signal.Text.Length > 1);
        }
    }

    [Theory]
    [InlineData(300)]
    [InlineData(1200)]
    public void FrequencyBandEdgesAreAvailableForLiveReception(int tone)
    {
        float[] samples = IndependentPcm("-.-. --.- / -.. . / -..- -..- ----- - . ... - / -.-", tone);
        CwLiveDecoder decoder = new(8000, 1);
        List<CwLiveSignal> observations = [];
        for (int offset = 0; offset < samples.Length; offset += 800)
            observations.AddRange(decoder.Push(samples.AsSpan(offset, Math.Min(800, samples.Length - offset)), tone).Signals);
        Assert.Contains(observations, signal => signal.Text.Contains("XX0TEST", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(450, 1)]
    [InlineData(450, 3)]
    [InlineData(620, 1)]
    [InlineData(620, 3)]
    [InlineData(780, 1)]
    [InlineData(780, 3)]
    public void AutomaticSelectionLeavesWeakInterferenceForStrongCwButManualSelectionDoesNot(double interferenceTone, int maximumSignals)
    {
        float[] cw = IndependentPcm("-.-. --.- / -.. . / -..- -..- ----- - . ... - / -.-", 700);
        CwLiveDecoder automatic = new(8000, 1);
        CwLiveDecoder manual = new(8000, 1);
        List<CwLiveSignal> received = [];
        for (int start = 0; start < cw.Length + 8000; start += 800)
        {
            float[] block = Enumerable.Range(start, 800).Select(index =>
                (float)(0.004 * Math.Sin(2 * Math.PI * interferenceTone * index / 8000)) +
                (index >= 8000 && index - 8000 < cw.Length ? cw[index - 8000] : 0)).ToArray();
            received.AddRange(automatic.Push(block, maximumSignals: maximumSignals).Signals.Where(signal => signal.IsSelected));
            CwLiveReception locked = manual.Push(block, interferenceTone, maximumSignals: maximumSignals);
            Assert.InRange(locked.SelectedToneFrequencyHz!.Value, interferenceTone - 30, interferenceTone + 30);
        }
        Assert.Contains(received, signal => Math.Abs(signal.ToneFrequencyHz - 700) < 20 &&
            signal.Text.Contains("XX0TEST", StringComparison.Ordinal) && signal.Confidence > 0.65);
    }

    [Fact]
    public void CloselySpacedStrongerStationCannotProduceConfidentSelectedText()
    {
        float[] selected = IndependentPcm("-..- -..- .---- - . ... - / -.-", 700, amplitude: 0.12);
        float[] neighbor = IndependentPcm("-.-. --.- / -.. . / -..- -..- ----- - . ... - / -.-", 790, amplitude: 0.5);
        float[] mixed = new float[Math.Max(selected.Length, neighbor.Length) + 16000];
        for (int index = 0; index < mixed.Length; index++)
            mixed[index] = (index < selected.Length ? selected[index] : 0) + (index < neighbor.Length ? neighbor[index] : 0);
        CwAudioDecodeResult result = CwAudioDecoder.Decode(mixed, 8000, 1, 700);
        Assert.True(result.Confidence < 0.65);
        Assert.True(result.ToneAnalysis.HasCompetingTone);
    }

    [Fact]
    public void LongContinuousTransmissionDoesNotEmitTruncatedMessageAtBufferLimit()
    {
        float[] sentence = IndependentPcm("-.-. --.- / -.. . / -..- -..- ----- - . ... - / -.-", 700);
        CwStreamingDecoder decoder = new(8000, 1, new() { EmitOnSilence = true }) { TargetToneFrequency = 700 };
        for (int repeat = 0; repeat < 8; repeat++)
            for (int offset = 0; offset < sentence.Length; offset += 800)
                Assert.Empty(decoder.Push(sentence.AsSpan(offset, Math.Min(800, sentence.Length - offset))));
        Assert.True(decoder.DiscardedLongMessages > 0);
        Assert.Empty(decoder.Push(new float[16000]));
        List<CwAudioDecodeResult> completed = [];
        for (int offset = 0; offset < sentence.Length; offset += 800)
            completed.AddRange(decoder.Push(sentence.AsSpan(offset, Math.Min(800, sentence.Length - offset))));
        completed.AddRange(decoder.Push(new float[16000]));
        Assert.Equal("CQ DE XX0TEST K", Assert.Single(completed).Text);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(35)]
    [InlineData(48)]
    public void FinalDecoderPreservesSlowWordSpacesAndFastDots(int wordsPerMinute)
    {
        float[] samples = IndependentPcm("-.-. --.- / -.. . / -..- -..- ----- - . ... - / -.-", 700,
            wordsPerMinute: wordsPerMinute);
        CwStreamingDecoder decoder = new(8000, 1, new() { EmitOnSilence = true }) { TargetToneFrequency = 700 };
        List<CwAudioDecodeResult> completed = [];
        for (int start = 0; start < samples.Length; start += 800)
            completed.AddRange(decoder.Push(samples.AsSpan(start, Math.Min(800, samples.Length - start))));
        completed.AddRange(decoder.Push(new float[16000]));
        Assert.Equal("CQ DE XX0TEST K", Assert.Single(completed).Text);
        Assert.InRange(completed[0].WordsPerMinute, wordsPerMinute * 0.9, wordsPerMinute * 1.1);
    }

    // Независимый генератор: явные точки/тире, собственные длительности, фазовый накопитель,
    // плавные фронты, неравномерный ключ, дрейф и шум. Не использует encoder продукта.
    private static float[] IndependentPcm(string morse, double tone, double amplitude = 0.3,
        double jitter = 0, double drift = 0, double noise = 0, int wordsPerMinute = 20)
    {
        const int sampleRate = 8000;
        Random random = new(7183);
        List<float> pcm = new(new float[800]);
        double phase = 0;
        void Append(double units, bool keyed)
        {
            int count = (int)Math.Round(sampleRate * 1.2 / wordsPerMinute * units * (1 + jitter * (random.NextDouble() * 2 - 1)));
            for (int index = 0; index < count; index++)
            {
                double seconds = pcm.Count / (double)sampleRate;
                phase += 2 * Math.PI * (tone + drift * seconds) / sampleRate;
                double edge = Math.Min(1, Math.Min(index, count - index - 1) / 24d);
                double fading = 0.75 + 0.25 * Math.Cos(seconds * 0.7);
                pcm.Add((float)((keyed ? amplitude * Math.Sin(phase) * edge * fading : 0) + noise * (random.NextDouble() * 2 - 1)));
            }
        }
        string[] words = morse.Split(" / ", StringSplitOptions.None);
        for (int word = 0; word < words.Length; word++)
        {
            string[] letters = words[word].Split(' ');
            for (int letter = 0; letter < letters.Length; letter++)
            {
                for (int mark = 0; mark < letters[letter].Length; mark++)
                {
                    Append(letters[letter][mark] == '.' ? 1 : 3, true);
                    if (mark + 1 < letters[letter].Length) Append(1, false);
                }
                if (letter + 1 < letters.Length) Append(3, false);
            }
            if (word + 1 < words.Length) Append(7, false);
        }
        Append(3, false);
        return pcm.ToArray();
    }
}
