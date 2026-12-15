using System.Buffers.Binary;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Audio.Signal;
using NAudio.Wave;

namespace CWCopilot.UnitTests;

public sealed class RemoteAudioTests
{
    [Fact]
    public void ResamplerKeepsCwToneAndRejectsAliasingAcrossArbitraryCaptureBlocks()
    {
        const int sourceRate = 48000;
        float[] source = Enumerable.Range(0, sourceRate).Select(index =>
            (float)(0.4 * Math.Sin(2 * Math.PI * 700 * index / sourceRate) +
                0.4 * Math.Sin(2 * Math.PI * 9000 * index / sourceRate))).ToArray();
        Pcm16StreamEncoder encoder = new(sourceRate, 1);
        List<byte> encoded = [];
        for (int start = 0; start < source.Length; start += 317)
            encoded.AddRange(encoder.Push(source.AsSpan(start, Math.Min(317, source.Length - start))));
        float[] decoded = new float[encoded.Count / 2];
        byte[] bytes = encoded.ToArray();
        for (int index = 0; index < decoded.Length; index++)
            decoded[index] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(index * 2)) / (float)short.MaxValue;
        Assert.InRange(decoded.Length, 15980, 16000);
        Assert.InRange(GoertzelToneDetector.MeasureAmplitude(decoded, 16000, 700), 0.36, 0.42);
        Assert.InRange(GoertzelToneDetector.MeasureAmplitude(decoded, 16000, 7000), 0, 0.03);
    }

    [Fact]
    public void PlaybackSkipsOldBufferedAudioAfterNetworkBurstWithoutOpeningADevice()
    {
        using FakePlayer player = new();
        using LivePcmPlayback playback = new(player);
        byte[] tenthSecond = new byte[3200];
        for (int packet = 0; packet < 20; packet++) playback.Push(tenthSecond);
        Assert.InRange(playback.BufferedMilliseconds, 0, 350);
        playback.Push(tenthSecond, discontinuity: true);
        Assert.InRange(playback.BufferedMilliseconds, 99, 101);
        Assert.Equal(PlaybackState.Playing, player.PlaybackState);
        playback.Volume = 0.25f;
        Assert.Equal(0.25f, player.Volume);
    }

    [Fact]
    public void RecordingFinalizesPortableWaveAndPreservesMissingAudioAsSilence()
    {
        string path = Path.Combine(Path.GetTempPath(), $"cwcopilot-recording-{Guid.NewGuid():N}.wav");
        try
        {
            byte[] pcm = Enumerable.Range(0, 3200).Select(index => (byte)(index % 127)).ToArray();
            using (PcmWaveRecorder recording = new(path))
            {
                recording.Append(pcm);
                recording.AppendSilence(TimeSpan.FromMilliseconds(200));
                recording.Append(pcm);
                Assert.InRange(recording.Duration.TotalMilliseconds, 399, 401);
                recording.Flush();
            }
            using WaveFileReader reader = new(path);
            Assert.Equal(16000, reader.WaveFormat.SampleRate);
            Assert.Equal(16, reader.WaveFormat.BitsPerSample);
            Assert.Equal(1, reader.WaveFormat.Channels);
            Assert.InRange(reader.TotalTime.TotalMilliseconds, 399, 401);
            byte[] buffer = new byte[12800];
            Assert.Equal(buffer.Length, reader.Read(buffer, 0, buffer.Length));
            Assert.Equal(pcm, buffer[..3200]);
            Assert.All(buffer[3200..9600], value => Assert.Equal(0, value));
            Assert.Equal(pcm, buffer[9600..]);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void SavedAudioCanBeDecodedAgainAndReplayedThroughTrainingPcm()
    {
        string path = Path.Combine(Path.GetTempPath(), $"cwcopilot-replay-{Guid.NewGuid():N}.wav");
        try
        {
            float[] original = CwPcmGenerator.Generate("CQ DE XX0TEST K", 20);
            Pcm16StreamEncoder encoder = new(8000, 1);
            using (PcmWaveRecorder recording = new(path))
            {
                recording.AppendSilence(TimeSpan.FromMilliseconds(200));
                recording.Append(encoder.Push(original));
                recording.AppendSilence(TimeSpan.FromSeconds(2));
            }
            Assert.Contains(WaveFileCwStreamDecoder.Decode(path, targetToneFrequency: 700), result => result.Text.Contains("XX0TEST", StringComparison.Ordinal));
            float[] replay = WaveFileTrainingReplay.Read(path);
            Assert.Equal("CQ DE XX0TEST K", CwAudioDecoder.Decode(replay, 8000, 1, 700).Text);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void RecordingReviewKeepsWholeRepliesBeyondTenSecondWindows()
    {
        string path = Path.Combine(Path.GetTempPath(), $"cwcopilot-review-{Guid.NewGuid():N}.wav");
        string[] messages = ["XX0TEST DE XX1TEST UR RST 599 599 BK", "XX1TEST DE XX0TEST TU 73 SK"];
        try
        {
            Pcm16StreamEncoder encoder = new(8000, 1);
            using (PcmWaveRecorder recording = new(path))
            {
                foreach (string message in messages)
                {
                    recording.Append(encoder.Push(CwPcmGenerator.Generate(message, 20)));
                    recording.AppendSilence(TimeSpan.FromSeconds(2));
                }
            }

            IReadOnlyList<CwAudioDecodeResult> results = WaveFileCwStreamDecoder.Decode(path, targetToneFrequency: 700);

            Assert.Equal(messages, results.Select(result => result.Text));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void RecordingDoesNotCompressLongReceptionGap()
    {
        string path = Path.Combine(Path.GetTempPath(), $"cwcopilot-gap-{Guid.NewGuid():N}.wav");
        try
        {
            using (PcmWaveRecorder recording = new(path)) recording.AppendSilence(TimeSpan.FromSeconds(25));
            using WaveFileReader reader = new(path);
            Assert.Equal(TimeSpan.FromSeconds(25), reader.TotalTime);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private sealed class FakePlayer : IWavePlayer
    {
        public WaveFormat OutputWaveFormat { get; private set; } = new(16000, 16, 1);
        public PlaybackState PlaybackState { get; private set; }
        public float Volume { get; set; }
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;
        public void Init(IWaveProvider waveProvider) { ArgumentNullException.ThrowIfNull(waveProvider); OutputWaveFormat = waveProvider.WaveFormat; }
        public void Play() => PlaybackState = PlaybackState.Playing;
        public void Pause() => PlaybackState = PlaybackState.Paused;
        public void Stop() { PlaybackState = PlaybackState.Stopped; PlaybackStopped?.Invoke(this, new StoppedEventArgs()); }
        public void Dispose() => Stop();
    }
}
