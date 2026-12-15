using CWCopilot.AI;

namespace CWCopilot.UnitTests;

public sealed class AiCwReplyPolicyTests
{
    [Fact]
    public void WrapsSafeProviderBodyInLocalCallsignEnvelope()
    {
        AiCwReplyDecision decision = new AiCwReplyPolicy().Evaluate(
            "  wx   hr fine ",
            "XX0TEST",
            "XX1TEST",
            20);

        Assert.True(decision.Allowed);
        Assert.Equal("allowed", decision.Code);
        Assert.Equal("WX HR FINE", decision.NormalizedBody);
        Assert.Equal("XX1TEST DE XX0TEST WX HR FINE BK", decision.Message);
        Assert.True(decision.EstimatedDuration > TimeSpan.Zero);
    }

    [Fact]
    public void RejectsUnsupportedCharactersInsteadOfGuessing()
    {
        AiCwReplyDecision decision = new AiCwReplyPolicy().Evaluate(
            "HELLO !",
            "XX0TEST",
            "XX1TEST",
            20);

        Assert.False(decision.Allowed);
        Assert.Equal("unsupported_character", decision.Code);
        Assert.Null(decision.Message);
    }

    [Theory]
    [InlineData("XX0TEST TNX")]
    [InlineData("XX1TEST TNX")]
    [InlineData("TNX XX0TEST FER CALL")]
    public void RejectsCallsignOutsideTheExactExpectedEnvelope(string body)
    {
        AiCwReplyDecision decision = new AiCwReplyPolicy().Evaluate(
            body,
            "XX0TEST",
            "XX1TEST",
            20);

        Assert.False(decision.Allowed);
        Assert.Equal("callsign_in_body", decision.Code);
    }

    [Theory]
    [InlineData(
        "XX1TEST DE XX0TEST TNX FER CALL BK",
        "TNX FER CALL")]
    [InlineData(
        "DE XX0TEST WX HR FINE K",
        "WX HR FINE")]
    public void RemovesOnlyTheExpectedProviderEnvelope(
        string body,
        string expectedNormalizedBody)
    {
        AiCwReplyDecision decision = new AiCwReplyPolicy().Evaluate(
            body,
            "XX0TEST",
            "XX1TEST",
            20);

        Assert.True(decision.Allowed);
        Assert.Equal("allowed_envelope_normalized", decision.Code);
        Assert.Equal(expectedNormalizedBody, decision.NormalizedBody);
        Assert.Equal(
            $"XX1TEST DE XX0TEST {expectedNormalizedBody} BK",
            decision.Message);
    }

    [Fact]
    public void RejectsAnEnvelopeContainingTheExpectedCallsignAgainInTheBody()
    {
        AiCwReplyDecision decision = new AiCwReplyPolicy().Evaluate(
            "XX1TEST DE XX0TEST TNX XX1TEST BK",
            "XX0TEST",
            "XX1TEST",
            20);

        Assert.False(decision.Allowed);
        Assert.Equal("callsign_in_body", decision.Code);
    }

    [Fact]
    public void RejectsReplyExceedingDurationLimit()
    {
        AiCwReplyPolicy policy = new(new AiCwReplyPolicyOptions
        {
            MaximumDuration = TimeSpan.FromSeconds(1)
        });

        AiCwReplyDecision decision = policy.Evaluate(
            "TNX FER CALL",
            "XX0TEST",
            "XX1TEST",
            20);

        Assert.False(decision.Allowed);
        Assert.Equal("duration_too_long", decision.Code);
    }
}
