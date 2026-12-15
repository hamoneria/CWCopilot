namespace CWCopilot.Contracts;

public static class AgentEventCodes
{
    public const string AudioNotConfigured = "audio.not_configured";
    public const string AudioDisconnected = "audio.disconnected";
    public const string AudioFaulted = "audio.faulted";
    public const string RadioNotConfigured = "radio.not_configured";
    public const string RadioDisconnected = "radio.disconnected";
    public const string RadioFaulted = "radio.faulted";
    public const string SimulationRxStarted = "simulation.rx_started";
    public const string SimulationRxCompleted = "simulation.rx_completed";
    public const string SimulationRxCancelled = "simulation.rx_cancelled";
    public const string SimulationRxDecoded = "simulation.rx_decoded";

    public static string For(AgentEventType type) => type switch
    {
        AgentEventType.AgentStarted => "agent.started",
        AgentEventType.StatusChanged => "status.changed",
        AgentEventType.OperatorLeaseAcquired => "operator.lease_acquired",
        AgentEventType.OperatorLeaseRenewed => "operator.lease_renewed",
        AgentEventType.OperatorLeaseReleased => "operator.lease_released",
        AgentEventType.OperatorHandoffRequested => "operator.handoff_requested",
        AgentEventType.OperatorHandoffResolved => "operator.handoff_resolved",
        AgentEventType.StopRequested => "safety.stop_requested",
        AgentEventType.CwDecoded => "cw.decoded",
        AgentEventType.QsoRobotArmed => "robot.armed",
        AgentEventType.QsoRobotDisarmed => "robot.disarmed",
        AgentEventType.Warning => "warning",
        AgentEventType.Error => "error",
        AgentEventType.CwTransmitStarted => "cw.tx_started",
        AgentEventType.AudioVisualizationUpdated => "audio.visualization_updated",
        AgentEventType.QsoLogged => "qso.logged",
        AgentEventType.CwReceptionUpdated => "cw.reception_updated",
        _ => "unknown"
    };
}
