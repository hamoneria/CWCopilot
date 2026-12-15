package app.cwcopilot.mobile.core.model

data class WireValue<T>(
    val raw: String,
    val known: T?,
)

enum class AgentActivity {
    Idle,
    Receiving,
    PreparingReply,
    AwaitingConfirmation,
    Transmitting,
    Stopping,
    Faulted,
}

enum class AgentConnectionState {
    NotConfigured,
    Disconnected,
    Connecting,
    Connected,
    Faulted,
}

enum class AgentRunMode {
    Manual,
    SemiAutomatic,
    QsoRobot,
    AiRobot,
}

enum class AgentEventType {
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
}

enum class OperatorHandoffState {
    Pending,
    Approved,
    Denied,
    Expired,
}

inline fun <reified T : Enum<T>> String.toWireValue(): WireValue<T> =
    WireValue(
        raw = this,
        known = enumValues<T>().firstOrNull { it.name.equals(this, ignoreCase = true) },
    )
