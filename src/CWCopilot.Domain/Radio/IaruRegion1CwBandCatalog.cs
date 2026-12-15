namespace CWCopilot.Domain.Radio;

public static class IaruRegion1CwBandCatalog
{
    public const string PlanId = "IARU-R1-recommendation";

    public static IReadOnlyList<CwBandRecommendation> Bands { get; } =
        Array.AsReadOnly(
        [
            Create("160 m", 1_810_000, 2_000_000, 1_810_000, 1_838_000, 1_836_000),
            Create("80 m", 3_500_000, 3_800_000, 3_500_000, 3_570_000, 3_560_000),
            Create("40 m", 7_000_000, 7_200_000, 7_000_000, 7_040_000, 7_030_000),
            Create("30 m", 10_100_000, 10_150_000, 10_100_000, 10_130_000, 10_116_000),
            Create("20 m", 14_000_000, 14_350_000, 14_000_000, 14_070_000, 14_060_000),
            Create("17 m", 18_068_000, 18_168_000, 18_068_000, 18_095_000, 18_086_000),
            Create("15 m", 21_000_000, 21_450_000, 21_000_000, 21_070_000, 21_060_000),
            Create("12 m", 24_890_000, 24_990_000, 24_890_000, 24_915_000, 24_906_000),
            Create("10 m", 28_000_000, 29_700_000, 28_000_000, 28_070_000, 28_060_000),
            Create("6 m", 50_000_000, 52_000_000, 50_000_000, 50_200_000, 50_060_000),
            Create("2 m", 144_000_000, 146_000_000, 144_025_000, 144_100_000, 144_050_000),
            Create("70 cm", 430_000_000, 440_000_000, 432_000_000, 432_100_000, 432_050_000)
        ]);

    public static CwBandRecommendation? Find(RadioFrequency frequency) =>
        Bands.FirstOrDefault(band => band.Contains(frequency));

    private static CwBandRecommendation Create(
        string name,
        long bandStart,
        long bandEnd,
        long cwStart,
        long cwEnd,
        long suggestedFrequency) =>
        new(
            name,
            new RadioFrequency(bandStart),
            new RadioFrequency(bandEnd),
            new RadioFrequency(cwStart),
            new RadioFrequency(cwEnd),
            new RadioFrequency(suggestedFrequency),
            PlanId);
}
