using CWCopilot.Domain.Radio;

namespace CWCopilot.Radio.Icom;

public static class CwReceiveFrequencySelector
{
    private static readonly BandChoice[] Choices =
    [
        new(1_800_000, 2_000_000, 1_830_000),
        new(3_500_000, 3_800_000, 3_550_000),
        new(7_000_000, 7_200_000, 7_030_000),
        new(10_100_000, 10_150_000, 10_120_000),
        new(14_000_000, 14_350_000, 14_060_000),
        new(18_068_000, 18_168_000, 18_080_000),
        new(21_000_000, 21_450_000, 21_060_000),
        new(24_890_000, 24_990_000, 24_900_000),
        new(28_000_000, 29_700_000, 28_060_000),
        new(50_000_000, 54_000_000, 50_090_000),
        new(144_000_000, 146_000_000, 144_050_000),
        new(430_000_000, 440_000_000, 432_050_000)
    ];

    public static RadioFrequency SelectForCurrentBand(RadioFrequency current)
    {
        BandChoice? choice = FindChoice(current);
        return choice is null
            ? current
            : new RadioFrequency(choice.DiagnosticHertz);
    }

    public static IReadOnlyList<RadioFrequency> CreateDiagnosticScan(
        RadioFrequency current,
        long spanHertz = 5_000,
        long stepHertz = 500)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(spanHertz);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stepHertz);
        BandChoice? choice = FindChoice(current);
        if (choice is null)
        {
            return [current];
        }

        long first = Math.Max(choice.MinimumHertz, choice.DiagnosticHertz - spanHertz);
        long last = Math.Min(choice.MaximumHertz, choice.DiagnosticHertz + spanHertz);
        List<RadioFrequency> result = [];
        for (long hertz = first; hertz <= last; hertz += stepHertz)
        {
            result.Add(new RadioFrequency(hertz));
        }

        return result;
    }

    private static BandChoice? FindChoice(RadioFrequency current) =>
        Choices.FirstOrDefault(choice =>
            current.Hertz >= choice.MinimumHertz && current.Hertz <= choice.MaximumHertz);

    private sealed record BandChoice(
        long MinimumHertz,
        long MaximumHertz,
        long DiagnosticHertz);
}
