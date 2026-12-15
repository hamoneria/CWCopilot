using CWCopilot.Agent;

namespace CWCopilot.UnitTests;

public sealed class AgentAccessAuthenticatorTests
{
    private const string ViewerToken = "synthetic-viewer-access-token-000000000000";
    private const string OperatorToken = "synthetic-operator-access-token-0000000000";
    private const string RobotToken = "synthetic-robot-access-token-0000000000000";

    [Theory]
    [InlineData(ViewerToken, AgentAccessRole.Viewer)]
    [InlineData(OperatorToken, AgentAccessRole.Operator)]
    [InlineData(RobotToken, AgentAccessRole.Robot)]
    public void ReturnsRoleBoundToMatchingCredential(string supplied, AgentAccessRole expected)
    {
        AgentOptions options = new(new Uri("http://0.0.0.0:7310"))
        {
            RemoteAccessEnabled = true,
            ViewerAccessToken = ViewerToken,
            OperatorAccessToken = OperatorToken,
            RobotAccessToken = RobotToken
        };

        Assert.Equal(expected, AgentAccessAuthenticator.Authenticate(options, supplied));
    }

    [Fact]
    public void LegacyCredentialRetainsFullCompatibility()
    {
        AgentOptions options = new(new Uri("http://0.0.0.0:7310"))
        {
            RemoteAccessEnabled = true,
            AccessToken = RobotToken
        };

        Assert.Equal(
            AgentAccessRole.Robot,
            AgentAccessAuthenticator.Authenticate(options, RobotToken));
        Assert.Null(AgentAccessAuthenticator.Authenticate(options, "invalid-token"));
    }
}
