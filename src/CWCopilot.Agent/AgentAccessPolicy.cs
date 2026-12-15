namespace CWCopilot.Agent;

public static class AgentAccessPolicy
{
    public static AgentAccessRole GetRequiredRole(string method, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (HttpMethods.IsGet(method) ||
            path.Equals("/api/v1/control/stop", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/v1/radio/receive/start", StringComparison.OrdinalIgnoreCase))
        {
            return AgentAccessRole.Viewer;
        }

        if (path.Equals("/api/v1/robot/arm", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/v1/robot/cw/send", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/v1/session/start", StringComparison.OrdinalIgnoreCase))
        {
            return AgentAccessRole.Robot;
        }

        return AgentAccessRole.Operator;
    }

    public static bool Allows(AgentAccessRole granted, AgentAccessRole required) =>
        granted >= required;
}
