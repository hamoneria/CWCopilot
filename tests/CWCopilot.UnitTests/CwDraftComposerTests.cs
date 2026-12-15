using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.UnitTests;

public sealed class CwDraftComposerTests
{
    [Theory]
    [InlineData(6, false)]
    [InlineData(6, true)]
    [InlineData(14, true)]
    [InlineData(20, true)]
    [InlineData(48, true)]
    public void EveryPartFitsAndPreservesAllWords(int speed, bool humanized)
    {
        string source = string.Join(' ', Enumerable.Repeat("XX0TEST/P DE XX1TEST RST 599 NAME TESTOP QTH TESTVILLE BK", 8));
        TimeSpan limit = TimeSpan.FromSeconds(45);
        var parts = CwDraftComposer.Split(source, speed, humanized, 120, limit);
        Assert.True(parts.Count > 1);
        Assert.Equal(source, string.Join(' ', parts));
        foreach (string part in parts)
        {
            Assert.InRange(part.Length, 1, 120);
            for (int seed = 1; seed <= 25; seed++)
                Assert.True(HumanizedCwKeyingPlanner.Create(part, speed, humanized, seed).TotalDuration <= limit);
        }
    }

    [Fact]
    public void TransliteratesOnlyOnRequestAndNeverSilentlyDropsInvalidWords()
    {
        Assert.Equal("PRIVET MIR YOZH XX0TEST/P", CwDraftComposer.Transliterate("Привет мир ёж XX0TEST/P"));
        Assert.ThrowsAny<ArgumentException>(() => CwDraftComposer.Split("XX0TEST/P", 20, false, 5, TimeSpan.FromSeconds(45)));
        Assert.ThrowsAny<ArgumentException>(() => CwDraftComposer.Split("XX0TEST #", 20, false, 120, TimeSpan.FromSeconds(45)));
    }
}
