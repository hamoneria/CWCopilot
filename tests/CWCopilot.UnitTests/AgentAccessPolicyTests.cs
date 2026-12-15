using CWCopilot.Agent;

namespace CWCopilot.UnitTests;

public sealed class AgentAccessPolicyTests
{
    [Theory]
    [InlineData("GET", "/api/v1/status")]
    [InlineData("GET", "/api/v1/events")]
    [InlineData("POST", "/api/v1/control/stop")]
    [InlineData("POST", "/api/v1/radio/receive/start")]
    public void ViewerCanObserveAndRequestEmergencyStop(string method, string path) =>
        Assert.Equal(AgentAccessRole.Viewer, AgentAccessPolicy.GetRequiredRole(method, path));

    [Theory]
    [InlineData("POST", "/api/v1/operator/lease")]
    [InlineData("POST", "/api/v1/radio/receive/configure")]
    [InlineData("POST", "/api/v1/radio/cw/send")]
    [InlineData("PUT", "/api/v1/settings/operator")]
    [InlineData("PUT", "/api/v1/settings/hardware")]
    public void OperatorRoleIsRequiredForManualControl(string method, string path) =>
        Assert.Equal(AgentAccessRole.Operator, AgentAccessPolicy.GetRequiredRole(method, path));

    [Theory]
    [InlineData("POST", "/api/v1/robot/arm")]
    [InlineData("DELETE", "/api/v1/robot/arm")]
    [InlineData("POST", "/api/v1/robot/cw/send")]
    public void RobotRoleIsRequiredForAutomaticTx(string method, string path) =>
        Assert.Equal(AgentAccessRole.Robot, AgentAccessPolicy.GetRequiredRole(method, path));

    [Fact]
    public void HigherRolesIncludeLowerPrivileges()
    {
        Assert.True(AgentAccessPolicy.Allows(AgentAccessRole.Robot, AgentAccessRole.Operator));
        Assert.True(AgentAccessPolicy.Allows(AgentAccessRole.Operator, AgentAccessRole.Viewer));
        Assert.False(AgentAccessPolicy.Allows(AgentAccessRole.Viewer, AgentAccessRole.Operator));
        Assert.False(AgentAccessPolicy.Allows(AgentAccessRole.Operator, AgentAccessRole.Robot));
    }
}
