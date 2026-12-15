using CWCopilot.Agent.Training;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Signal;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class TrainingAudioTests
{
    [Fact]
    public void DelayedReceiverDrainsRetainedPcmEvenAfterAnotherReceiverHasCaughtUp()
    {
        ManualClock clock = new(); TrainingEther ether = new(clock);
        ether.Configure(new(0, 1));
        float[] original = CwPcmGenerator.Generate("XX1TEST", 24);
        ether.Transmit(new("synthetic-sender", 14_060_000, original));
        clock.Advance(TimeSpan.FromSeconds(original.Length / 8000d + 3));
        _ = ether.Receive(new("fast-receiver", 14_060_000, null, 800));
        List<float> received = [];
        long cursor = 0;
        while (received.Count < original.Length)
        {
            TrainingAudioBlock block = ether.Receive(new("delayed-receiver", 14_060_000, cursor, 800));
            Assert.False(block.Discontinuity);
            Assert.Equal(cursor + block.Samples.Length, block.NextCursor);
            Assert.NotEmpty(block.Samples);
            cursor = block.NextCursor;
            received.AddRange(block.Samples);
        }
        Assert.Equal(original, received.Take(original.Length));
    }

    [Fact]
    public void ReceiverReportsARealGapOnlyAfterTransmissionDataWasEvicted()
    {
        ManualClock clock = new(); TrainingEther ether = new(clock);
        ether.Transmit(new("synthetic-first", 14_060_000, new float[8000]));
        clock.Advance(TimeSpan.FromSeconds(4));
        ether.Transmit(new("synthetic-next", 14_060_000, new float[8000]));
        TrainingAudioBlock gap = ether.Receive(new("delayed-receiver", 14_060_000, 0, 800));
        Assert.True(gap.Discontinuity);
        Assert.Equal(32000, gap.NextCursor);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.False(ether.Receive(new("delayed-receiver", 14_060_000, gap.NextCursor, 800)).Discontinuity);
    }

    [Theory]
    [InlineData(12, "CQ DE XX0TEST K")]
    [InlineData(20, "CQ DE XX0TEST K")]
    [InlineData(30, "CQ DE XX0TEST K")]
    [InlineData(24, "XX0TEST DE XX1TEST K")]
    public void LiveDecoderReceivesPcmWithoutReferenceText(int wpm, string text)
    {
        float[] pcm = [.. new float[1600], .. CwPcmGenerator.Generate(text, wpm), .. new float[16000]];
        CwStreamingDecoder decoder = new(8000, 1, new CwStreamingDecoderOptions { EmitOnSilence = true });
        List<CwAudioDecodeResult> results = [];
        for (int i = 0; i < pcm.Length; i += 320)
            results.AddRange(decoder.Push(pcm.AsSpan(i, Math.Min(320, pcm.Length - i))));
        Assert.Equal(text, string.Join(' ', results.Select(r => r.Text)));
    }

    [Fact]
    public void LongIdleNoiseDoesNotSplitTheFollowingCallsignAtBufferLimit()
    {
        string text = "CQ CQ DE XX0TEST K";
        float[] pcm = [.. Enumerable.Repeat(0.001f, 8000 * 25), .. CwPcmGenerator.Generate(text, 20), .. new float[16000]];
        CwStreamingDecoder decoder = new(8000, 1, new CwStreamingDecoderOptions { EmitOnSilence = true });
        List<CwAudioDecodeResult> results = [];
        for (int i = 0; i < pcm.Length; i += 800)
            results.AddRange(decoder.Push(pcm.AsSpan(i, Math.Min(800, pcm.Length - i))));
        Assert.Equal(text, Assert.Single(results).Text);
    }

    [Fact]
    public void EtherMixesPcmFiltersOtherBandAndStopsMidTransmission()
    {
        ManualClock clock = new(); TrainingEther ether = new(clock);
        ether.Configure(new(0, 1, 0));
        ether.Transmit(new("station-a", 14_060_000, Enumerable.Repeat(0.25f, 8000).ToArray()));
        ether.Transmit(new("station-b", 14_060_000, Enumerable.Repeat(0.5f, 8000).ToArray()));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.All(ether.Receive(new("receiver", 14_060_000, 0, 320)).Samples, s => Assert.Equal(0.75f, s));
        Assert.All(ether.Receive(new("receiver", 7_030_000, 0, 320)).Samples, s => Assert.Equal(0, s));
        Assert.All(ether.Receive(new("station-a", 14_060_000, 0, 320)).Samples, s => Assert.Equal(0.5f, s));
        ether.Stop("station-b"); clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.All(ether.Receive(new("receiver", 14_060_000, 800, 320)).Samples, s => Assert.Equal(0.25f, s));
    }

    [Fact]
    public void DetuningShiftsAudioToneWithoutChangingKeyDuration()
    {
        ManualClock clock = new();
        TrainingEther ether = new(clock);
        ether.Configure(new(0, 1));
        float[] tone = Enumerable.Range(0, 8000).Select(index => (float)(0.5 * Math.Sin(2 * Math.PI * 700 * index / 8000))).ToArray();
        ether.Transmit(new("synthetic-sender", 14_060_100, tone));
        clock.Advance(TimeSpan.FromMilliseconds(200));
        float[] pcm = ether.Receive(new("receiver", 14_060_000, 0, 1600)).Samples;
        double shifted = GoertzelToneDetector.MeasureAmplitude(pcm, 8000, 800);
        double original = GoertzelToneDetector.MeasureAmplitude(pcm, 8000, 700);
        Assert.True(shifted > original * 20);
        clock.Advance(TimeSpan.FromMilliseconds(700));
        Assert.Equal(1, ether.Status.ActiveTransmissions);
        clock.Advance(TimeSpan.FromMilliseconds(101));
        Assert.Equal(0, ether.Status.ActiveTransmissions);
    }

    [Fact]
    public void ExerciseVariantIsReproducibleAndStopOnlyStopsExerciseStations()
    {
        ManualClock clock = new();
        TrainingEther ether = new(clock);
        TrainingScenarios scenarios = new(ether);
        TrainingScenarioRequest request = new("drifting-hand", Seed: 7183);
        TrainingScenarioReceipt first = scenarios.Start(request);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        float[] firstPcm = ether.Receive(new("receiver", request.FrequencyHz, 0, 800)).Samples;
        scenarios.Stop();
        clock.Advance(TimeSpan.FromSeconds(2));
        TrainingScenarioReceipt second = scenarios.Start(request);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        float[] secondPcm = ether.Receive(new("receiver", request.FrequencyHz, 16800, 800)).Samples;
        Assert.Equal(first.DurationSeconds, second.DurationSeconds);
        Assert.Equal(firstPcm, secondPcm);
        ether.Transmit(new("user-station", request.FrequencyHz, new float[8000]));
        scenarios.Stop();
        Assert.Equal(1, ether.Status.ActiveTransmissions);
    }

    [Fact]
    public void FinishedExerciseRestoresConditionsEvenWithoutAnActiveReceiver()
    {
        ManualClock clock = new();
        TrainingEther ether = new(clock);
        ether.Configure(new(0.03));
        TrainingScenarios scenarios = new(ether);
        TrainingScenarioReceipt exercise = scenarios.Start(new("clean"));

        clock.Advance(TimeSpan.FromSeconds(exercise.DurationSeconds + 3));

        Assert.Equal(0.03, ether.Status.NoiseLevel);
        Assert.Equal(0, ether.Status.ActiveTransmissions);
    }

    [Theory]
    [InlineData("clean", 700, "CQ DE XX0TEST K")]
    [InlineData("fading", 700, "CQ DE XX0TEST K")]
    [InlineData("drifting-hand", 700, "CQ DE XX0TEST K")]
    [InlineData("impulses", 700, "CQ DE XX0TEST K")]
    [InlineData("two-signals", 940, "CQ DE XX1TEST K")]
    public void EveryBuiltInExercisePassesThroughPcmDecoder(string scenario, double tone, string expected)
    {
        ManualClock clock = new();
        TrainingEther ether = new(clock);
        TrainingScenarios scenarios = new(ether);
        TrainingScenarioReceipt receipt = scenarios.Start(new(scenario));
        CwStreamingDecoder decoder = new(8000, 1, new() { EmitOnSilence = true }) { TargetToneFrequency = tone };
        long cursor = 0;
        List<CwAudioDecodeResult> completed = [];
        for (double seconds = 0; seconds < receipt.DurationSeconds + 3; seconds += 0.1)
        {
            clock.Advance(TimeSpan.FromMilliseconds(100));
            TrainingAudioBlock block = ether.Receive(new("receiver", 14_060_000, cursor, 800));
            cursor = block.NextCursor;
            completed.AddRange(decoder.Push(block.Samples));
        }
        CwAudioDecodeResult result = Assert.Single(completed);
        if (scenario == "fading" && result.Text != expected) Assert.True(result.Confidence < 0.65);
        else Assert.Equal(expected, result.Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(30)]
    public void AutomaticToneSelectionReceivesReplyAfterNoisyIdle(int idleSeconds)
    {
        ManualClock clock = new();
        TrainingEther ether = new(clock);
        CwLiveDecoder live = new(8000, 1);
        CwStreamingDecoder decoder = new(8000, 1, new() { EmitOnSilence = true });
        const string expected = "XX0TEST DE XX1TEST XX1TEST K";
        float[] pcm = CwPcmGenerator.Generate(expected, 24);
        List<CwAudioDecodeResult> completed = [];
        List<double?> selectedTones = [];
        long cursor = 0;
        for (int blockIndex = 0; blockIndex < idleSeconds * 10 + pcm.Length / 800 + 35; blockIndex++)
        {
            if (blockIndex == idleSeconds * 10) ether.Transmit(new("synthetic-station", 14_060_000, pcm));
            clock.Advance(TimeSpan.FromMilliseconds(100));
            TrainingAudioBlock block = ether.Receive(new("receiver", 14_060_000, cursor, 800));
            cursor = block.NextCursor;
            CwLiveReception reception = live.Push(block.Samples);
            decoder.TargetToneFrequency = reception.SelectedToneFrequencyHz;
            selectedTones.Add(reception.SelectedToneFrequencyHz);
            completed.AddRange(decoder.Push(block.Samples));
        }
        Assert.True(completed.Any(result => result.Text == expected && result.Confidence >= 0.65),
            string.Join("; ", completed.Select(result => $"{result.Text}: {result.Confidence:F2}")) +
            " | tones: " + string.Join(",", selectedTones.Distinct()));
    }

    [Fact]
    public void AutomaticDecoderPreservesReportBeginningAtEveryCaptureBlockOffset()
    {
        const string expected = "XX1TEST DE XX0TEST R UR RST 599 599 BK";
        float[] pcm = CwPcmGenerator.Generate(expected, 24);
        for (int offsetMilliseconds = 0; offsetMilliseconds < 100; offsetMilliseconds += 10)
        {
            ManualClock clock = new();
            TrainingEther ether = new(clock);
            CwLiveDecoder live = new(8000, 1);
            CwStreamingDecoder decoder = new(8000, 1, new() { EmitOnSilence = true });
            List<CwAudioDecodeResult> completed = [];
            long cursor = 0;
            for (int blockIndex = 0; blockIndex < pcm.Length / 800 + 65; blockIndex++)
            {
                if (blockIndex == 30)
                {
                    clock.Advance(TimeSpan.FromMilliseconds(offsetMilliseconds));
                    ether.Transmit(new("synthetic-station", 14_060_000, pcm));
                    clock.Advance(TimeSpan.FromMilliseconds(100 - offsetMilliseconds));
                }
                else clock.Advance(TimeSpan.FromMilliseconds(100));
                TrainingAudioBlock block = ether.Receive(new("receiver", 14_060_000, cursor, 800));
                cursor = block.NextCursor;
                CwLiveReception reception = live.Push(block.Samples);
                decoder.TargetToneFrequency = reception.SelectedToneFrequencyHz;
                completed.AddRange(decoder.Push(block.Samples));
            }
            Assert.True(completed.Any(result => result.Text == expected && result.Confidence >= 0.65),
                $"Offset {offsetMilliseconds} ms: " + string.Join("; ", completed.Select(result => result.Text)));
            Assert.InRange(completed.Single(result => result.Text == expected).WordsPerMinute, 23, 25);
        }
    }

    [Fact]
    public void SystemClockAdjustmentDoesNotSkipVirtualAudioOrEndTransmission()
    {
        ManualClock clock = new();
        TrainingEther ether = new(clock);
        ether.Configure(new(0, 1));
        ether.Transmit(new("synthetic-station", 14_060_000, Enumerable.Repeat(0.25f, 8000).ToArray()));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        TrainingAudioBlock first = ether.Receive(new("receiver", 14_060_000, 0, 800));
        clock.AdjustWallClock(TimeSpan.FromHours(1));
        clock.Advance(TimeSpan.FromMilliseconds(100));

        TrainingAudioBlock next = ether.Receive(new("receiver", 14_060_000, first.NextCursor, 800));

        Assert.False(next.Discontinuity);
        Assert.Equal(1600, next.NextCursor);
        Assert.All(next.Samples, sample => Assert.Equal(0.25f, sample));
        Assert.Equal(1, ether.Status.ActiveTransmissions);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        private long _timestamp;
        public override DateTimeOffset GetUtcNow() => _now;
        public override long GetTimestamp() => _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan duration) { _now += duration; _timestamp += duration.Ticks; }
        public void AdjustWallClock(TimeSpan delta) => _now += delta;
    }
}
