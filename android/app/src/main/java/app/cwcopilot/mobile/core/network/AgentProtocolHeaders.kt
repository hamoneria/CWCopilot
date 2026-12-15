package app.cwcopilot.mobile.core.network

object AgentProtocolHeaders {
    const val ACCESS_TOKEN = "X-CWCopilot-Access-Token"
    const val CLIENT_INSTANCE = "X-CWCopilot-Client-Instance"
    const val PROTOCOL_VERSION = "1.0"
    const val LEASE = "X-CWCopilot-Operator-Lease"
    const val HANDOFF_CLAIM = "X-CWCopilot-Handoff-Claim"
}
