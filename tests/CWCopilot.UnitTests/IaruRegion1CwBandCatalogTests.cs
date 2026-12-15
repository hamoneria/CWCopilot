using CWCopilot.Domain.Radio;

namespace CWCopilot.UnitTests;

public sealed class IaruRegion1CwBandCatalogTests
{
    [Theory]
    [InlineData(14_060_000, "20 m")]
    [InlineData(144_050_000, "2 m")]
    [InlineData(432_050_000, "70 cm")]
    public void FindsPopularHfVhfAndUhfBands(long frequencyHertz, string expectedName)
    {
        CwBandRecommendation band = Assert.IsType<CwBandRecommendation>(
            IaruRegion1CwBandCatalog.Find(new RadioFrequency(frequencyHertz)));

        Assert.Equal(expectedName, band.Name);
        Assert.True(band.CwStart >= band.BandStart);
        Assert.True(band.CwEnd <= band.BandEnd);
    }

    [Fact]
    public void DoesNotPresentOutOfPlanFrequencyAsKnownBand()
    {
        Assert.Null(IaruRegion1CwBandCatalog.Find(new RadioFrequency(123_456_789)));
    }
}
