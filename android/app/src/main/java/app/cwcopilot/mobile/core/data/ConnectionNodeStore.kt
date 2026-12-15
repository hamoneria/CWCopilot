package app.cwcopilot.mobile.core.data

import android.content.Context
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import app.cwcopilot.mobile.core.network.AgentJson
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.serialization.builtins.ListSerializer
import java.util.UUID

private val Context.connectionDataStore by preferencesDataStore(
    name = "connection_nodes",
)

class ConnectionNodeStore(
    private val context: Context,
    private val credentialStore: CredentialStore,
) {
    private val mutex = Mutex()

    val catalog: Flow<ConnectionNodeCatalog> = context.connectionDataStore.data.map { preferences ->
        val nodes = preferences[NodesKey]
            ?.let(::decodeNodes)
            .orEmpty()
        ConnectionNodeCatalog(
            nodes = nodes,
            selectedNodeId = preferences[SelectedNodeKey],
        )
    }

    suspend fun save(
        draft: ConnectionNodeDraft,
        accessToken: String?,
    ): ConnectionNode = mutex.withLock {
        val normalizedOrigin = AgentOriginValidator.normalize(
            draft.origin,
            draft.trustedHttp,
        )
        val displayName = draft.displayName.trim()
        require(!draft.rustDeskCompatibility || normalizedOrigin.startsWith("http://"))
        require(displayName.isNotEmpty()) { "Node name is required." }
        require(displayName.length <= 80) { "Node name is too long." }

        val current = catalog.first()
        val existing = draft.id?.let { id -> current.nodes.firstOrNull { it.id == id } }
        val nodeId = existing?.id ?: UUID.randomUUID().toString()
        val normalizedToken = accessToken?.trim().orEmpty()
        require(draft.accessMode in setOf("Trusted", "Password", "Token"))
        require(draft.accessMode == "Trusted" || normalizedToken.isNotEmpty() ||
            existing?.accessMode == draft.accessMode && existing.credentialId != null)
        val credentialId = when {
            draft.accessMode == "Trusted" -> null
            normalizedToken.isNotEmpty() -> UUID.randomUUID().toString()
            else -> existing?.credentialId
        }
        if (draft.accessMode != "Trusted" && normalizedToken.isNotEmpty()) {
            credentialStore.put(checkNotNull(credentialId), normalizedToken)
        }

        val node = ConnectionNode(
            id = nodeId,
            displayName = displayName,
            origin = normalizedOrigin,
            trustedHttp = draft.trustedHttp,
            credentialId = credentialId,
            accessMode = draft.accessMode,
            rustDeskCompatibility = draft.rustDeskCompatibility,
        )
        val updated = current.nodes.filterNot { it.id == node.id } + node
        try {
            context.connectionDataStore.edit { preferences ->
                preferences[NodesKey] = AgentJson.format.encodeToString(
                    ListSerializer(ConnectionNode.serializer()), updated)
                preferences[SelectedNodeKey] = node.id
            }
        } catch (failure: Exception) {
            if (credentialId != null && credentialId != existing?.credentialId) runCatching { credentialStore.delete(credentialId) }
            throw failure
        }
        if (credentialId != existing?.credentialId) existing?.credentialId?.let { runCatching { credentialStore.delete(it) } }
        node
    }

    suspend fun select(id: String) {
        val current = catalog.first()
        require(current.nodes.any { it.id == id }) { "Unknown connection node." }
        context.connectionDataStore.edit { it[SelectedNodeKey] = id }
    }

    suspend fun delete(id: String) = mutex.withLock {
        val current = catalog.first()
        val removed = current.nodes.firstOrNull { it.id == id } ?: return@withLock
        removed.credentialId?.let { credentialStore.delete(it) }
        val remaining = current.nodes.filterNot { it.id == id }
        context.connectionDataStore.edit { preferences ->
            preferences[NodesKey] = AgentJson.format.encodeToString(
                ListSerializer(ConnectionNode.serializer()),
                remaining,
            )
            if (preferences[SelectedNodeKey] == id) {
                if (remaining.isEmpty()) {
                    preferences.remove(SelectedNodeKey)
                } else {
                    preferences[SelectedNodeKey] = remaining.first().id
                }
            }
        }
    }

    suspend fun getCredential(node: ConnectionNode): String? =
        node.credentialId?.let { credentialStore.get(it) }

    suspend fun getClientInstanceId(): String = mutex.withLock {
        val preferences = context.connectionDataStore.data.first()
        preferences[ClientInstanceIdKey]?.let { return@withLock it }
        val generated = "android-${UUID.randomUUID()}"
        context.connectionDataStore.edit { it[ClientInstanceIdKey] = generated }
        generated
    }

    private fun decodeNodes(value: String): List<ConnectionNode> =
        runCatching {
            AgentJson.format.decodeFromString(
                ListSerializer(ConnectionNode.serializer()),
                value,
            )
        }.getOrDefault(emptyList())

    private companion object {
        val NodesKey = stringPreferencesKey("nodes")
        val SelectedNodeKey = stringPreferencesKey("selected_node_id")
        val ClientInstanceIdKey = stringPreferencesKey("client_instance_id")
    }
}
