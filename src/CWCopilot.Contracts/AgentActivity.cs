namespace CWCopilot.Contracts;

public enum AgentActivity
{
    Idle,
    Receiving,
    PreparingReply,
    AwaitingConfirmation,
    Transmitting,
    Stopping,
    Faulted
}
