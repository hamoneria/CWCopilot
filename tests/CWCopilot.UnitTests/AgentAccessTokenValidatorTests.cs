using CWCopilot.Agent;

namespace CWCopilot.UnitTests;

public sealed class AgentAccessTokenValidatorTests
{
    private const string Expected = "synthetic-remote-access-token-000000000000";

    [Fact]
    public void AcceptsExactToken() =>
        Assert.True(AgentAccessTokenValidator.IsAuthorized(Expected, Expected));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("synthetic-remote-access-token-000000000001")]
    [InlineData("synthetic-remote-access-token-000000000000-extra")]
    public void RejectsMissingOrDifferentToken(string? supplied) =>
        Assert.False(AgentAccessTokenValidator.IsAuthorized(Expected, supplied));
}
