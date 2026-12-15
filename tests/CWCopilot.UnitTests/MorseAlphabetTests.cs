using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.UnitTests;

public sealed class MorseAlphabetTests
{
    [Fact]
    public void EncodesAndDecodesInternationalMorse()
    {
        string encoded = MorseAlphabet.EncodeText("CQ TEST");

        Assert.Equal("-.-. --.- / - . ... -", encoded);
        Assert.True(MorseAlphabet.TryDecode("--.-", out char character));
        Assert.Equal('Q', character);
    }

    [Fact]
    public void CollapsesRepeatedWhitespaceIntoWordSeparators()
    {
        string encoded = MorseAlphabet.EncodeText("  CQ\t  TEST  ");

        Assert.Equal("-.-. --.- / - . ... -", encoded);
    }
}
