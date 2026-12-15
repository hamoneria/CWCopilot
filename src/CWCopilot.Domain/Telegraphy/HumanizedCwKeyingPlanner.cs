namespace CWCopilot.Domain.Telegraphy;

public static class HumanizedCwKeyingPlanner
{
    public static MorseKeyingPlan Create(
        string text,
        int wordsPerMinute,
        bool humanizedTiming,
        int timingSeed = 0)
    {
        MorseKeyingPlan precise = MorseKeyingEncoder.Encode(text, wordsPerMinute);
        if (!humanizedTiming || precise.Text.IndexOf(' ') < 0)
        {
            return precise;
        }

        string[] words = precise.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        DeterministicGenerator generator = new(
            timingSeed == 0 ? CreateStableSeed(precise.Text, wordsPerMinute) : timingSeed);
        HumanizationParameters parameters = GetParameters(wordsPerMinute);
        List<CwTransmissionSegment> segments = [];
        List<MorseKeyingEvent> events = [];
        int wordIndex = 0;
        while (wordIndex < words.Length)
        {
            int remaining = words.Length - wordIndex;
            int chunkSize = Math.Min(
                remaining,
                generator.Next(parameters.MinimumWordsPerSegment,
                    parameters.MaximumWordsPerSegment + 1));
            if (wordIndex == 0 && remaining > 1 && chunkSize == remaining)
            {
                chunkSize = remaining - 1;
            }
            string segmentText = string.Join(' ', words.AsSpan(wordIndex, chunkSize).ToArray());
            int minimumSegmentWpm = wordsPerMinute >= 6 ? 6 : 5;
            int maximumSegmentWpm = wordsPerMinute <= 48 ? 48 : 60;
            int segmentWpm = Math.Clamp(
                wordsPerMinute + generator.Next(
                    -parameters.MaximumWpmDrift,
                    parameters.MaximumWpmDrift + 1),
                minimumSegmentWpm,
                maximumSegmentWpm);
            MorseKeyingPlan segmentPlan = MorseKeyingEncoder.Encode(segmentText, segmentWpm);
            events.AddRange(segmentPlan.Events);
            wordIndex += chunkSize;

            TimeSpan pause = TimeSpan.Zero;
            if (wordIndex < words.Length)
            {
                double units = parameters.MinimumPauseUnits +
                    (generator.NextDouble() *
                        (parameters.MaximumPauseUnits - parameters.MinimumPauseUnits));
                if (generator.NextDouble() < parameters.HesitationProbability)
                {
                    units += parameters.MaximumHesitationUnits * generator.NextDouble();
                }

                pause = TimeSpan.FromMilliseconds((1200d / wordsPerMinute) * units);
                events.Add(new MorseKeyingEvent(IsKeyDown: false, pause));
            }

            segments.Add(new CwTransmissionSegment(segmentPlan.Text, segmentWpm, pause));
        }

        return new MorseKeyingPlan(
            precise.Text,
            wordsPerMinute,
            precise.UnitDuration,
            events.AsReadOnly(),
            segments.AsReadOnly());
    }

    // Консервативная оценка для разбиения черновика до выбора случайного ритма.
    public static TimeSpan MaximumPause(int wordsPerMinute)
    {
        HumanizationParameters p = GetParameters(wordsPerMinute);
        double units = Math.Max(7d * wordsPerMinute / SlowestSpeed(wordsPerMinute),
            p.MaximumPauseUnits + p.MaximumHesitationUnits);
        return TimeSpan.FromMilliseconds(units * 1200d / wordsPerMinute) + TimeSpan.FromTicks(10);
    }

    public static int SlowestSpeed(int wordsPerMinute) =>
        Math.Max(wordsPerMinute >= 6 ? 6 : 5, wordsPerMinute - GetParameters(wordsPerMinute).MaximumWpmDrift);

    public static string DescribeSpeed(int wordsPerMinute) => wordsPerMinute switch
    {
        <= 7 => "first steps",
        <= 10 => "relaxed on-air pace",
        <= 15 => "comfortable everyday pace",
        <= 20 => "confident intermediate pace",
        <= 25 => "fast experienced pace",
        <= 29 => "high-speed pace",
        _ => "high-speed CW"
    };

    public static string DescribeHumanization(int wordsPerMinute) => wordsPerMinute switch
    {
        <= 7 => "noticeable pauses and speed drift",
        <= 10 => "moderate pauses and speed drift",
        <= 15 => "small pauses and speed drift",
        <= 20 => "light timing variation",
        <= 25 => "occasional light timing variation",
        _ => "barely noticeable timing variation"
    };

    public static int DeriveSeed(int baseSeed, int sequence)
    {
        unchecked
        {
            uint value = (uint)(baseSeed == 0 ? 0x43_57_43_57 : baseSeed);
            value ^= (uint)sequence * 0x9E3779B9u;
            value ^= value >> 16;
            value *= 0x7FEB352Du;
            value ^= value >> 15;
            return (int)(value == 0 ? 1 : value);
        }
    }

    private static HumanizationParameters GetParameters(int wordsPerMinute) =>
        wordsPerMinute switch
        {
            <= 7 => new(1, 2, 2, 8.5, 14, 0.40, 8),
            <= 10 => new(1, 2, 2, 7.8, 11.5, 0.30, 6),
            <= 15 => new(1, 3, 1, 7.3, 9.5, 0.20, 4),
            <= 20 => new(2, 3, 1, 6.8, 8.3, 0.12, 2.5),
            <= 25 => new(2, 4, 1, 6.7, 7.8, 0.08, 1.5),
            _ => new(3, 5, 1, 6.8, 7.4, 0.04, 1)
        };

    private static int CreateStableSeed(string text, int wordsPerMinute)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (char character in text)
            {
                hash ^= character;
                hash *= 16777619;
            }

            hash ^= (uint)wordsPerMinute;
            hash *= 16777619;
            return (int)(hash == 0 ? 1 : hash);
        }
    }

    private sealed record HumanizationParameters(
        int MinimumWordsPerSegment,
        int MaximumWordsPerSegment,
        int MaximumWpmDrift,
        double MinimumPauseUnits,
        double MaximumPauseUnits,
        double HesitationProbability,
        double MaximumHesitationUnits);

    private struct DeterministicGenerator(int seed)
    {
        private uint _state = (uint)(seed == 0 ? 1 : seed);

        public int Next(int minimum, int maximum)
        {
            if (minimum >= maximum)
            {
                return minimum;
            }

            return minimum + (int)(NextUInt32() % (uint)(maximum - minimum));
        }

        public double NextDouble() => NextUInt32() / ((double)uint.MaxValue + 1d);

        private uint NextUInt32()
        {
            uint value = _state;
            value ^= value << 13;
            value ^= value >> 17;
            value ^= value << 5;
            _state = value == 0 ? 1u : value;
            return _state;
        }
    }
}
