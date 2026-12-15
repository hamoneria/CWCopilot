using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom;

namespace CWCopilot.UnitTests;

public sealed class CwReceiveFrequencySelectorTests
{
    [Theory]
    [InlineData(7_074_000, 7_030_000)]
    [InlineData(14_074_000, 14_060_000)]
    [InlineData(144_174_000, 144_050_000)]
    [InlineData(432_174_000, 432_050_000)]
    public void SelectsDiagnosticCwFrequencyInsideCurrentBand(long current, long expected)
    {
        RadioFrequency selected = CwReceiveFrequencySelector.SelectForCurrentBand(
            new RadioFrequency(current));

        Assert.Equal(expected, selected.Hertz);
    }

    [Fact]
    public void KeepsUnknownBandFrequency()
    {
        RadioFrequency current = new(118_000_000);

        RadioFrequency selected = CwReceiveFrequencySelector.SelectForCurrentBand(current);

        Assert.Equal(current, selected);
    }

    [Fact]
    public void CreatesBoundedDiagnosticScanAroundCwFrequency()
    {
        IReadOnlyList<RadioFrequency> frequencies = CwReceiveFrequencySelector.CreateDiagnosticScan(
            new RadioFrequency(144_174_000));

        Assert.Equal(21, frequencies.Count);
        Assert.Equal(144_045_000, frequencies[0].Hertz);
        Assert.Equal(144_050_000, frequencies[10].Hertz);
        Assert.Equal(144_055_000, frequencies[^1].Hertz);
    }
}
