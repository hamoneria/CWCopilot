using System.Text.Json;
using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Signal;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Telegraphy;
using NAudio.Wave;

namespace CWCopilot.DecoderBench;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(args.Length, 1);
            Totals totals = new();
            if (args.Length == 0) Synthetic(totals);
            else MeasureDirectory(args[0], totals);
            if (totals.Clips == 0) throw new InvalidDataException();
            Console.WriteLine(JsonSerializer.Serialize(totals));
            return totals.FalsePositives == 0 && totals.Matched == totals.Clips ? 0 : 1;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.Error.WriteLine("Не удалось измерить набор. Для каждого короткого WAV нужен одноимённый TXT с эталоном.");
            return 2;
        }
    }

    private static void MeasureDirectory(string directory, Totals totals)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "*.wav").Order(StringComparer.Ordinal))
        {
            string label = Path.ChangeExtension(file, ".txt");
            if (new FileInfo(label).Length > 4096) throw new InvalidDataException();
            string expected = string.Join(' ', File.ReadAllText(label).ToUpperInvariant()
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            using AudioFileReader reader = new(file);
            if (reader.TotalTime > TimeSpan.FromSeconds(75) || reader.WaveFormat.SampleRate is < 8000 or > 96000 ||
                reader.WaveFormat.Channels is < 1 or > 2 || reader.Length <= 0) throw new InvalidDataException();
            float[] samples = new float[reader.Length / sizeof(float)];
            int offset = 0;
            while (offset < samples.Length)
            {
                int read = reader.Read(samples, offset, samples.Length - offset);
                if (read == 0) throw new InvalidDataException();
                offset += read;
            }
            Measure(totals, samples, reader.WaveFormat.SampleRate, reader.WaveFormat.Channels, expected);
        }
    }

    private static void Synthetic(Totals totals)
    {
        Random random = new(714);
        const int rate = CwPcmGenerator.SampleRate;
        foreach (int speed in new[] { 12, 18, 24, 30 })
            foreach (int tone in new[] { 550, 750, 950 })
                foreach (string expected in new[] { "CQ DE XX1TEST/P K", "XX0TEST DE XX1TEST UR 5NN BK", "TU 73 SK", "" })
                {
                    float[] signal = expected.Length > 0
                        ? CwPcmGenerator.Generate(HumanizedCwKeyingPlanner.Create(expected, speed, true, tone), tone)
                        : new float[rate * 8];
                    float[] samples = new float[signal.Length + 4 * rate];
                    for (int i = 0; i < samples.Length; i++)
                    {
                        double noise = (random.NextDouble() * 2 - 1) * 0.015;
                        double fading = 0.7 + 0.3 * Math.Sin(i * 5d / rate);
                        samples[i] = (float)(noise + (i >= rate && i - rate < signal.Length ? signal[i - rate] * fading : 0));
                    }
                    Measure(totals, samples, rate, 1, expected);
                }
    }

    private static void Measure(Totals totals, float[] samples, int rate, int channels, string expected)
    {
        CwLiveDecoder live = new(rate, channels);
        CwStreamingDecoder decoder = new(rate, channels, new() { EmitOnSilence = true });
        List<CwAudioDecodeResult> results = [];
        int step = rate / 10 * channels;
        for (int offset = 0; offset < samples.Length; offset += step)
        {
            var block = samples.AsSpan(offset, Math.Min(step, samples.Length - offset));
            decoder.TargetToneFrequency = live.Push(block).SelectedToneFrequencyHz;
            results.AddRange(decoder.Push(block));
        }
        results.AddRange(decoder.Complete());
        string actual = string.Join(' ', results.Where(r => r.Confidence >= 0.65).Select(r => r.Text.Trim()));
        totals.Clips++;
        if (expected == actual) totals.Matched++;
        if (expected.Length == 0)
        {
            totals.NoiseClips++;
            if (actual.Length > 0) totals.FalsePositives++;
            return;
        }
        totals.Characters += expected.Length;
        totals.Edits += Distance(expected, actual);
        string[] calls = expected.Split(' ').Where(CqMessageParser.IsStationCallsign).ToArray();
        if (calls.Length > 0)
        {
            totals.CallTurns++;
            if (calls.SequenceEqual(actual.Split(' ').Where(CqMessageParser.IsStationCallsign))) totals.CallsMatched++;
        }
        if (CwReport.Parse(expected) is { } report)
        {
            totals.Reports++;
            if (CwReport.Parse(actual) == report) totals.ReportsMatched++;
        }
    }

    private static int Distance(string expected, string actual)
    {
        int[] row = Enumerable.Range(0, actual.Length + 1).ToArray();
        foreach (char c in expected)
        {
            int prior = row[0]++;
            for (int j = 1; j < row.Length; j++)
            {
                int old = row[j];
                row[j] = Math.Min(Math.Min(row[j - 1], old) + 1, prior + (c == actual[j - 1] ? 0 : 1));
                prior = old;
            }
        }
        return row[^1];
    }

    private sealed class Totals
    {
        public int Clips { get; set; }
        public int Matched { get; set; }
        public int Characters { get; set; }
        public int Edits { get; set; }
        public int CallTurns { get; set; }
        public int CallsMatched { get; set; }
        public int Reports { get; set; }
        public int ReportsMatched { get; set; }
        public int NoiseClips { get; set; }
        public int FalsePositives { get; set; }
    }
}
