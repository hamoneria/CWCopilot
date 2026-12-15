using CWCopilot.AI;

namespace CWCopilot.UnitTests;

public sealed class AiSensitiveToStringTests
{
    [Fact]
    public void RequestToStringContainsMetadataOnly()
    {
        AiReplyRequest request = new(
            AiConversationMode.Chat,
            "XX0TEST",
            "XX1TEST",
            "XX0TEST DE XX1TEST PRIVATE CHAT BK",
            [new AiConversationTurn(AiConversationRole.RemoteOperator, "PRIVATE HISTORY")],
            [new AiSharedFact("qth", "PRIVATE QTH")],
            72, CustomInstructions: "PRIVATE STYLE");

        string text = request.ToString();

        Assert.Contains("ReceivedCharacters", text, StringComparison.Ordinal);
        Assert.DoesNotContain("XX0TEST", text, StringComparison.Ordinal);
        Assert.DoesNotContain("XX1TEST", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NestedSensitiveTypesRedactTheirText()
    {
        AiConversationTurn turn = new(AiConversationRole.LocalOperator, "PRIVATE HISTORY");
        AiSharedFact fact = new("qth", "PRIVATE QTH");
        AiProviderReply reply = new("PRIVATE REPLY");
        AiCwReplyDecision decision = new(
            true,
            "allowed",
            "PRIVATE BODY",
            "XX1TEST DE XX0TEST PRIVATE BODY BK",
            35,
            TimeSpan.FromSeconds(10));

        string combined = $"{turn} {fact} {reply} {decision}";

        Assert.DoesNotContain("PRIVATE", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("XX0TEST", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("XX1TEST", combined, StringComparison.Ordinal);
        Assert.Contains("[redacted]", combined, StringComparison.Ordinal);
        Assert.Contains("MessageCharacters = 35", combined, StringComparison.Ordinal);
    }
}
