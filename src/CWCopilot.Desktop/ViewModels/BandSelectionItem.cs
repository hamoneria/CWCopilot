using CWCopilot.Domain.Radio;

namespace CWCopilot.Desktop.ViewModels;

public sealed record BandSelectionItem(CwBandRecommendation Recommendation)
{
    public string Name => Recommendation.Name;

    public string CwRange =>
        $"CW {Format(Recommendation.CwStart.Hertz)}–{Format(Recommendation.CwEnd.Hertz)} MHz";

    public long SuggestedFrequencyHz => Recommendation.SuggestedFrequency.Hertz;

    private static string Format(long frequencyHz) =>
        (frequencyHz / 1_000_000d).ToString("0.000###", System.Globalization.CultureInfo.InvariantCulture);
}
