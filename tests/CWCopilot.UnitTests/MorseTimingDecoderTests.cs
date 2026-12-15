using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.UnitTests;

public sealed class MorseTimingDecoderTests
{
    [Fact]
    public void DecodesDotsDashesCharacterAndWordGaps()
    {
        TimeSpan unit = TimeSpan.FromMilliseconds(60);
        MorseKeyingEvent[] events =
        [
            Down(3, unit), Up(1, unit), Down(1, unit), Up(1, unit),
            Down(3, unit), Up(1, unit), Down(1, unit), Up(3, unit),
            Down(3, unit), Up(1, unit), Down(3, unit), Up(1, unit),
            Down(1, unit), Up(1, unit), Down(3, unit), Up(7, unit),
            Down(3, unit), Up(3, unit), Down(1, unit), Up(7, unit)
        ];

        string text = MorseTimingDecoder.Decode(events, unit);

        Assert.Equal("CQ TE", text);
    }

    private static MorseKeyingEvent Down(int units, TimeSpan unit) =>
        new(true, unit * units);

    private static MorseKeyingEvent Up(int units, TimeSpan unit) =>
        new(false, unit * units);
}
