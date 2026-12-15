namespace CWCopilot.Contracts;

public enum AgentEventType
{
    AgentStarted,
    StatusChanged,
    OperatorLeaseAcquired,
    OperatorLeaseRenewed,
    OperatorLeaseReleased,
    OperatorHandoffRequested,
    OperatorHandoffResolved,
    StopRequested,
    CwDecoded,
    QsoRobotArmed,
    QsoRobotDisarmed,
    Warning,
    Error,
    CwTransmitStarted,
    AudioVisualizationUpdated,
    QsoLogged,
    CwReceptionUpdated
}
