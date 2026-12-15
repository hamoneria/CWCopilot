using CWCopilot.Web;

namespace CWCopilot.UnitTests;

public sealed class WebTransmitPolicyTests
{
    [Fact]
    public void CreatesBoundedPreviewInsideCwSegment()
    {
        WebTransmitPreview preview = WebTransmitPolicy.Create(
            new WebTransmitRequest("cq de xx0test", 20, 144_050_000, 13));

        Assert.Equal("CQ DE XX0TEST", preview.Text);
        Assert.Equal("2 m", preview.BandName);
        Assert.Contains("-.-.", preview.Morse, StringComparison.Ordinal);
        Assert.InRange(preview.DurationSeconds, 1, 45);
    }

    [Fact]
    public void RejectsFrequencyOutsideCwSegment()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            WebTransmitPolicy.Create(
                new WebTransmitRequest("XX0TEST", 20, 144_550_000, 13)));

        Assert.Contains("CW segment", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, 13)]
    [InlineData(49, 13)]
    [InlineData(20, 256)]
    public void RejectsUnsafeSpeedOrPower(int wordsPerMinute, int power)
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebTransmitPolicy.Create(
                new WebTransmitRequest("XX0TEST", wordsPerMinute, 144_050_000, power)));
    }
}
