using System.Text;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Desktop.ViewModels;

internal sealed class CwTransmitVisualizationPlan
{
    private const int MorseWindowCompletedCharacters = 34;
    private const int MorseWindowPendingCharacters = 22;
    private readonly IReadOnlyList<Checkpoint> _textCheckpoints;
    private readonly IReadOnlyList<Checkpoint> _morseCheckpoints;

    private CwTransmitVisualizationPlan(
        string text,
        string morse,
        TimeSpan totalDuration,
        IReadOnlyList<Checkpoint> textCheckpoints,
        IReadOnlyList<Checkpoint> morseCheckpoints)
    {
        Text = text;
        Morse = morse;
        TotalDuration = totalDuration;
        _textCheckpoints = textCheckpoints;
        _morseCheckpoints = morseCheckpoints;
    }

    public string Text { get; }

    public string Morse { get; }

    public TimeSpan TotalDuration { get; }

    public static CwTransmitVisualizationPlan Create(
        string text,
        int wordsPerMinute,
        bool humanizedTiming = false,
        int timingSeed = 0)
    {
        MorseKeyingPlan keyingPlan = HumanizedCwKeyingPlanner.Create(
            text,
            wordsPerMinute,
            humanizedTiming,
            timingSeed);
        StringBuilder morse = new();
        List<Checkpoint> textCheckpoints = [];
        List<Checkpoint> morseCheckpoints = [];
        TimeSpan elapsed = TimeSpan.Zero;
        int textIndex = 0;
        foreach (CwTransmissionSegment segment in keyingPlan.EffectiveSegments)
        {
            TimeSpan unitDuration = TimeSpan.FromMilliseconds(
                1200d / segment.WordsPerMinute);
            for (int segmentIndex = 0; segmentIndex < segment.Text.Length; segmentIndex++)
            {
                char character = segment.Text[segmentIndex];
                if (character == ' ')
                {
                    continue;
                }

                if (!MorseAlphabet.TryEncode(character, out string? pattern))
                {
                    throw new ArgumentException(
                        $"Character '{character}' has no Morse encoding.",
                        nameof(text));
                }

                string encoded = pattern!;
                for (int symbolIndex = 0; symbolIndex < encoded.Length; symbolIndex++)
                {
                    char symbol = encoded[symbolIndex];
                    morse.Append(symbol);
                    elapsed += unitDuration * (symbol == '.' ? 1 : 3);
                    morseCheckpoints.Add(new Checkpoint(elapsed, morse.Length));
                    if (symbolIndex < encoded.Length - 1)
                    {
                        elapsed += unitDuration;
                    }
                }

                textIndex++;
                textCheckpoints.Add(new Checkpoint(elapsed, textIndex));
                if (segmentIndex == segment.Text.Length - 1)
                {
                    continue;
                }

                if (segment.Text[segmentIndex + 1] == ' ')
                {
                    morse.Append(" / ");
                    elapsed += unitDuration * 7;
                    morseCheckpoints.Add(new Checkpoint(elapsed, morse.Length));
                    textIndex++;
                    textCheckpoints.Add(new Checkpoint(elapsed, textIndex));
                    segmentIndex++;
                }
                else
                {
                    morse.Append(' ');
                    elapsed += unitDuration * 3;
                    morseCheckpoints.Add(new Checkpoint(elapsed, morse.Length));
                }
            }

            if (segment.PauseAfter > TimeSpan.Zero)
            {
                morse.Append(" / ");
                elapsed += segment.PauseAfter;
                morseCheckpoints.Add(new Checkpoint(elapsed, morse.Length));
                textIndex++;
                textCheckpoints.Add(new Checkpoint(elapsed, textIndex));
            }
        }

        if (elapsed != keyingPlan.TotalDuration)
        {
            throw new InvalidOperationException(
                "The visual CW plan does not match the keying plan.");
        }

        return new CwTransmitVisualizationPlan(
            keyingPlan.Text,
            morse.ToString(),
            keyingPlan.TotalDuration,
            textCheckpoints.AsReadOnly(),
            morseCheckpoints.AsReadOnly());
    }

    public CwTransmitVisualizationFrame GetFrame(TimeSpan elapsed)
    {
        TimeSpan bounded = elapsed < TimeSpan.Zero
            ? TimeSpan.Zero
            : elapsed > TotalDuration
                ? TotalDuration
                : elapsed;
        int textCompletedLength = FindCompletedLength(_textCheckpoints, bounded);
        int morseCompletedLength = FindCompletedLength(_morseCheckpoints, bounded);
        (string morseCompleted, string morseCurrent, string morsePending) =
            CreateMorseWindow(morseCompletedLength);
        double fraction = TotalDuration > TimeSpan.Zero
            ? bounded.TotalMilliseconds / TotalDuration.TotalMilliseconds
            : 1;
        return new CwTransmitVisualizationFrame(
            Text[..textCompletedLength],
            textCompletedLength < Text.Length ? Text[textCompletedLength].ToString() : string.Empty,
            textCompletedLength < Text.Length - 1 ? Text[(textCompletedLength + 1)..] : string.Empty,
            morseCompleted,
            morseCurrent,
            morsePending,
            bounded,
            TotalDuration,
            fraction * 100);
    }

    private (string Completed, string Current, string Pending) CreateMorseWindow(
        int completedLength)
    {
        int windowStart = Math.Max(0, completedLength - MorseWindowCompletedCharacters);
        int windowEnd = Math.Min(Morse.Length, completedLength + 1 + MorseWindowPendingCharacters);
        string completed = Morse[windowStart..completedLength];
        if (windowStart > 0)
        {
            completed = $"…{completed}";
        }

        string current = completedLength < Morse.Length
            ? Morse[completedLength].ToString()
            : string.Empty;
        int pendingStart = Math.Min(Morse.Length, completedLength + 1);
        string pending = Morse[pendingStart..windowEnd];
        if (windowEnd < Morse.Length)
        {
            pending += "…";
        }

        return (completed, current, pending);
    }

    private static int FindCompletedLength(
        IReadOnlyList<Checkpoint> checkpoints,
        TimeSpan elapsed)
    {
        int low = 0;
        int high = checkpoints.Count - 1;
        int completed = 0;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            Checkpoint checkpoint = checkpoints[middle];
            if (checkpoint.CompletedAt <= elapsed)
            {
                completed = checkpoint.Length;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return completed;
    }

    private sealed record Checkpoint(TimeSpan CompletedAt, int Length);
}

internal sealed record CwTransmitVisualizationFrame(
    string TextCompleted,
    string TextCurrent,
    string TextPending,
    string MorseCompleted,
    string MorseCurrent,
    string MorsePending,
    TimeSpan Elapsed,
    TimeSpan TotalDuration,
    double ProgressPercent);
