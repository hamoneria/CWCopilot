package app.cwcopilot.mobile

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import app.cwcopilot.mobile.core.data.*
import app.cwcopilot.mobile.core.network.dto.StationAutomationDto
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.*
import kotlinx.coroutines.launch
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import app.cwcopilot.mobile.core.network.OperatorPanelRelay
import app.cwcopilot.mobile.core.network.RustDeskSocketFactory
import app.cwcopilot.mobile.core.network.OkHttpAgentTransport

data class ConnectionFormState(
    val nodeId: String? = null, val displayName: String = "", val origin: String = "",
    val accessToken: String = "", val accessMode: String = "Trusted", val hasSavedSecret: Boolean = false,
    val trustedHttp: Boolean = false, val visible: Boolean = false,
    val saving: Boolean = false, val invalid: Boolean = false,
    val rustDeskCompatibility: Boolean = false,
)
data class MainUiState(val catalog: ConnectionNodeCatalog = ConnectionNodeCatalog(),
    val agent: AgentSessionState = AgentSessionState(), val connectionForm: ConnectionFormState = ConnectionFormState())

class MainViewModel(private val nodeStore: ConnectionNodeStore, private val repository: AgentSessionRepository) : ViewModel() {
    private val form = MutableStateFlow(ConnectionFormState())
    private var isVisible = false
    private var connectJob: Job? = null
    private var panelRelay: OperatorPanelRelay? = null
    private var panelNode: String? = null
    val uiState = combine(nodeStore.catalog, repository.state, form, ::MainUiState)
        .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), MainUiState())

    fun onVisible() { if (!isVisible) { isVisible = true; reconnect() } }
    fun onHidden() { isVisible = false; connectJob?.cancel(); repository.stop() }
    fun showConnectionForm(newConnection: Boolean = false) {
        val selected = if (newConnection) null else uiState.value.catalog.selectedNode
        form.value = ConnectionFormState(nodeId = selected?.id, displayName = selected?.displayName.orEmpty(),
            origin = selected?.origin.orEmpty(), trustedHttp = selected?.trustedHttp ?: false,
            accessMode = selected?.accessMode ?: "Trusted", hasSavedSecret = selected?.credentialId != null, visible = true,
            rustDeskCompatibility = selected?.rustDeskCompatibility ?: false)
    }
    fun hideConnectionForm() { form.value = ConnectionFormState() }
    fun updateDisplayName(value: String) { form.value = form.value.copy(displayName = value, invalid = false) }
    fun updateOrigin(value: String) { form.value = form.value.copy(origin = value, invalid = false) }
    fun updateAccessToken(value: String) { form.value = form.value.copy(accessToken = value, invalid = false) }
    fun updateAccessMode(value: String) { form.value = form.value.copy(accessMode = value, accessToken = "", invalid = false) }
    fun updateTrustedHttp(value: Boolean) { form.value = form.value.copy(trustedHttp = value, invalid = false) }
    fun updateRustDesk(value: Boolean) { form.value = form.value.copy(rustDeskCompatibility = value, invalid = false) }
    fun saveConnection() {
        val current = form.value
        if (current.saving) return
        form.value = current.copy(saving = true, invalid = false)
        viewModelScope.launch {
            try {
                val secret = when {
                    current.accessMode == "Trusted" || current.accessToken.isEmpty() -> null
                    current.accessMode == "Password" -> StationPassword.encode(current.accessToken)
                    else -> current.accessToken.trim()
                }
                nodeStore.save(ConnectionNodeDraft(current.nodeId, current.displayName, current.origin,
                    current.trustedHttp, current.accessMode, current.rustDeskCompatibility), secret)
                closePanel()
                form.value = ConnectionFormState()
                reconnect()
            } catch (cancelled: CancellationException) { throw cancelled
            } catch (_: Exception) { form.value = current.copy(saving = false, invalid = true) }
        }
    }
    fun reconnect() {
        if (!isVisible) return
        connectJob?.cancel()
        connectJob = viewModelScope.launch {
            try {
                val node = nodeStore.catalog.first().selectedNode
                if (node == null) {
                    repository.stop()
                    if (!form.value.visible) form.value = ConnectionFormState(visible = true)
                    return@launch
                }
                val credential = nodeStore.getCredential(node)
                val clientId = nodeStore.getClientInstanceId()
                if (isVisible) repository.start(node, credential, clientId)
            } catch (cancelled: CancellationException) { throw cancelled
            } catch (_: Exception) { if (isVisible) showConnectionForm() }
        }
    }
    fun selectNode(id: String) { closePanel(); viewModelScope.launch { nodeStore.select(id); reconnect() } }
    fun deleteSelectedNode() {
        val selected = uiState.value.catalog.selectedNode ?: return
        connectJob?.cancel(); repository.stop()
        closePanel()
        viewModelScope.launch { nodeStore.delete(selected.id); form.value = ConnectionFormState(visible = true) }
    }
    fun stop() = repository.stopRadio()
    fun toggleSound() = repository.toggleSound()
    fun setSoundVolume(value: Float) = repository.setSoundVolume(value)
    fun takeControl() = repository.takeControl()
    fun releaseControl() = repository.releaseControl()
    fun requestControl() = repository.requestControl()
    fun resolveControl(approve: Boolean) = repository.resolveControl(approve)
    fun changeMode(mode: String) = repository.changeMode(mode)
    fun editDraft(value: String) = repository.editDraft(value)
    fun discardDraft() = repository.discardDraft()
    fun saveDraft() = repository.saveDraft()
    fun prepareCq() = repository.prepareCq()
    fun resetQso() = repository.resetQso()
    fun reply(sequence: Long) = repository.reply(sequence)
    fun startRobot(settings: StationAutomationDto) = repository.startRobot(settings)
    fun pauseRobot(afterCurrent: Boolean) = repository.pauseRobot(afterCurrent)
    fun startReceive(frequency: Long) = repository.startReceive(frequency)
    fun send(text: String, wpm: Int, frequency: Long, power: Int) = repository.sendCw(text, wpm, frequency, power)
    fun loadLogbook() = repository.loadLogbook()
    fun recoverSession() = repository.recoverSession()
    fun clearNotice() = repository.clearActionFailure()
    fun openAiPanel(open: (String?) -> Unit) {
        val node = uiState.value.catalog.selectedNode ?: return open(null)
        viewModelScope.launch {
            try {
                val address = withContext(Dispatchers.IO) {
                    val origin = AgentOriginValidator.normalize(node.origin, node.trustedHttp)
                    if (!node.rustDeskCompatibility) origin else synchronized(this@MainViewModel) {
                        if (panelNode != node.id || panelRelay == null) {
                            closePanel()
                            panelRelay = OperatorPanelRelay(origin, OkHttpAgentTransport.defaultEventClient().newBuilder()
                                .socketFactory(RustDeskSocketFactory()).followRedirects(false).followSslRedirects(false)
                                .retryOnConnectionFailure(false).build())
                            panelNode = node.id
                        }
                        checkNotNull(panelRelay).origin
                    }
                }
                if (uiState.value.catalog.selectedNode == node) open(address.trimEnd('/') + "/operator/#ai")
                else synchronized(this@MainViewModel) { if (panelNode == node.id) closePanel() }
            } catch (cancelled: CancellationException) { throw cancelled
            } catch (_: Exception) { open(null) }
        }
    }
    @Synchronized private fun closePanel() { panelRelay?.close(); panelRelay = null; panelNode = null }
    override fun onCleared() { closePanel(); super.onCleared() }
    class Factory(private val nodeStore: ConnectionNodeStore, private val repository: AgentSessionRepository) : ViewModelProvider.Factory {
        @Suppress("UNCHECKED_CAST")
        override fun <T : ViewModel> create(modelClass: Class<T>): T {
            require(modelClass.isAssignableFrom(MainViewModel::class.java))
            return MainViewModel(nodeStore, repository) as T
        }
    }
}
