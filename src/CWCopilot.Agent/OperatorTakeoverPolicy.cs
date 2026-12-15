using CWCopilot.Contracts;

namespace CWCopilot.Agent;

public static class OperatorTakeoverPolicy
{
    public static bool IsSafe(AgentStatusResponse status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return !status.Radio.IsTransmitting &&
            status.Activity != AgentActivity.Transmitting;
    }
}
