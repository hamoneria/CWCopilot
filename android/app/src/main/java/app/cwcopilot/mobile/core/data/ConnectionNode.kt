package app.cwcopilot.mobile.core.data

import kotlinx.serialization.Serializable

@Serializable
data class ConnectionNode(
    val id: String,
    val displayName: String,
    val origin: String,
    val trustedHttp: Boolean,
    val credentialId: String? = null,
    val accessMode: String = if (credentialId == null) "Trusted" else "Token",
    val rustDeskCompatibility: Boolean = false,
)

data class ConnectionNodeDraft(
    val id: String? = null,
    val displayName: String,
    val origin: String,
    val trustedHttp: Boolean,
    val accessMode: String = "Trusted",
    val rustDeskCompatibility: Boolean = false,
)

data class ConnectionNodeCatalog(
    val nodes: List<ConnectionNode> = emptyList(),
    val selectedNodeId: String? = null,
) {
    val selectedNode: ConnectionNode?
        get() = nodes.firstOrNull { it.id == selectedNodeId }
}
