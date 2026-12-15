package app.cwcopilot.mobile.core.data

import app.cwcopilot.mobile.core.network.*
import app.cwcopilot.mobile.core.network.dto.*
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.*
import java.io.IOException
import kotlin.math.roundToLong
import kotlin.random.Random
import okio.ByteString.Companion.decodeBase64

enum class AgentConnectionPhase { Offline, Connecting, Online, Reconnecting, Incompatible }
enum class AgentConnectionFailure { Unauthorized, Forbidden, Network, Protocol, Server }
enum class StationActionFailure { Rejected, Conflict, Unauthorized, Network, RadioPreparation, TransmittedReceiveOff, UncertainTransmit, StopUnconfirmed }
private class RadioPreparationFailure : Exception()
private class ConfirmedTransmissionRefreshFailure : Exception()
data class ReceivedCw(val sequence: Long, val timestampUtc: String, val text: String,
    val wordsPerMinute: Double, val toneFrequencyHz: Double, val radioFrequencyHz: Long?)

data class AgentSessionState(
    val nodeId: String? = null,
    val nodeDisplayName: String? = null,
    val phase: AgentConnectionPhase = AgentConnectionPhase.Offline,
    val health: AgentHealthDto? = null,
    val status: AgentStatusDto? = null,
    val receivedCw: List<ReceivedCw> = emptyList(),
    val audioVisualization: AgentAudioVisualizationFrameDto? = null,
    val lastEventSequence: Long? = null,
    val statusResyncCount: Int = 0,
    val failure: AgentConnectionFailure? = null,
    val session: StationSessionDto? = null,
    val sessionUpdatedAtNanos: Long = 0,
    val settings: AgentSettingsDto? = null,
    val reception: CwReceptionDto? = null,
    val uncertainCw: AgentDecodedCwMessageDto? = null,
    val hasControl: Boolean = false,
    val busy: Boolean = false,
    val stopping: Boolean = false,
    val stopConfirmed: Boolean = false,
    val actionFailure: StationActionFailure? = null,
    val handoff: OperatorHandoffSummaryDto? = null,
    val handoffRequested: Boolean = false,
    val draft: String = "",
    val draftDirty: Boolean = false,
    val draftConflict: Boolean = false,
    val logbook: AgentLogbookDto? = null,
    val soundEnabled: Boolean = false,
    val soundFailed: Boolean = false,
    val soundVolume: Float = .5f,
    val audioDropouts: Int = 0,
) {
    val supportsSession: Boolean get() = health?.capabilities?.contains("station-session") == true
    val online: Boolean get() = phase == AgentConnectionPhase.Online
    val automationRunning: Boolean get() = session?.runState in setOf("Starting", "Running", "Pausing")
    val canControl: Boolean get() = online && health?.accessRole in setOf("Operator", "Robot")
    val canEdit: Boolean get() = canControl && hasControl && !automationRunning && !busy && supportsSession
    val safe: Boolean get() = status?.activity != "Faulted" && status?.radio?.connectionState != "Faulted"
}

// Сессия, этапы QSO и автомат принадлежат серверу. Клиент сохраняет только неподтверждённый ввод.
class AgentSessionRepository(
    private val scope: CoroutineScope,
    private val transportProvider: AgentTransportProvider,
    private val backoffPolicy: ReconnectBackoffPolicy = ReconnectBackoffPolicy(),
    private val nanoTime: () -> Long = System::nanoTime,
    private val draftStore: SessionDraftStore = MemorySessionDraftStore(),
    private val pcmSink: StationPcmSink? = null,
) {
    private val mutableState = MutableStateFlow(AgentSessionState())
    val state: StateFlow<AgentSessionState> = mutableState.asStateFlow()
    private var observationJob: Job? = null
    private var commandJob: Job? = null
    private var renewalJob: Job? = null
    private var currentTransport: AgentTransport? = null
    private var lease: String? = null
    private var claim: String? = null
    private var generation = 0L
    private var commandSequence = 0L
    private var draftKey: String? = null
    private var soundJob: Job? = null
    private val soundGeneration = java.util.concurrent.atomic.AtomicLong()

    fun setSoundVolume(value: Float) { mutableState.update { it.copy(soundVolume = value.coerceIn(0f,1f)) } }
    fun stopSound() {
        soundGeneration.incrementAndGet()
        soundJob?.cancel(); soundJob = null
        if (pcmSink != null) synchronized(pcmSink) { runCatching { pcmSink?.reset() } }
        mutableState.update { it.copy(soundEnabled = false) }
    }
    fun toggleSound() {
        if (state.value.soundEnabled) { stopSound(); return }
        val transport = currentTransport ?: return
        if (!state.value.online || state.value.status?.audio?.isMonitoring != true || pcmSink == null) return
        val epoch = generation
        val soundEpoch = soundGeneration.incrementAndGet()
        update(epoch) { it.copy(soundEnabled = true, soundFailed = false, audioDropouts = 0) }
        soundJob = scope.launch(Dispatchers.IO) {
            var sequence = 0L
            try {
                transport.audio().collect { frame ->
                    ensureActive()
                    if (epoch != generation || !state.value.soundEnabled || state.value.status?.audio?.isMonitoring != true) return@collect
                    if (frame.sequence <= sequence) return@collect
                    val bytes = frame.pcm16.decodeBase64()?.toByteArray() ?: throw AgentProtocolException("Invalid audio encoding")
                    require(frame.sampleRate == 16000 && frame.channels == 1 && bytes.isNotEmpty() && bytes.size <= 64000 && bytes.size % 2 == 0)
                    synchronized(pcmSink) {
                        if (soundEpoch == soundGeneration.get() && epoch == generation && state.value.soundEnabled && state.value.status?.audio?.isMonitoring == true) {
                            if (frame.discontinuity || sequence > 0 && frame.sequence != sequence + 1) {
                                pcmSink.reset()
                                if (sequence > 0) update(epoch) { it.copy(audioDropouts = it.audioDropouts + 1) }
                            }
                            sequence = frame.sequence
                            if (!pcmSink.play(bytes, state.value.soundVolume)) { pcmSink.reset(); update(epoch) { it.copy(audioDropouts = it.audioDropouts + 1) } }
                        }
                    }
                }
                update(epoch) { it.copy(soundFailed = true) }
            } catch (cancelled: CancellationException) { throw cancelled
            } catch (_: Exception) { update(epoch) { it.copy(soundFailed = true) }
            } finally { synchronized(pcmSink) { if (soundEpoch == soundGeneration.get()) { runCatching { pcmSink.reset() }; update(epoch) { it.copy(soundEnabled = false) } } } }
        }
    }

    @Synchronized fun start(node: ConnectionNode, accessToken: String?, clientInstanceId: String) {
        stop()
        val epoch = ++generation
        val transport = transportProvider.create(node, accessToken, clientInstanceId)
        currentTransport = transport
        draftKey = draftStore.read("context:" + node.id)
        val savedDraft = draftKey?.let(draftStore::read)
        mutableState.value = AgentSessionState(nodeId = node.id, nodeDisplayName = node.displayName,
            phase = AgentConnectionPhase.Connecting,
            draft = savedDraft.orEmpty(), draftDirty = savedDraft != null)
        observationJob = scope.launch { observe(transport, epoch) }
    }

    @Synchronized fun stop() {
        stopSound()
        generation++
        observationJob?.cancel(); observationJob = null
        commandJob?.cancel(); commandJob = null
        renewalJob?.cancel(); renewalJob = null
        val oldTransport = currentTransport
        val oldLease = lease
        lease = null; claim = null; currentTransport = null
        // Освобождаем лишь ручное управление. Серверный автомат продолжает работу.
        if (oldTransport != null && oldLease != null) scope.launch {
            try { withTimeout(5_000) { oldTransport.releaseLease(oldLease) } } catch (_: Exception) { }
        }
        mutableState.update { it.copy(phase = AgentConnectionPhase.Offline, lastEventSequence = null,
            failure = null, hasControl = false, busy = false, handoffRequested = false,
            stopping = false, audioVisualization = null, reception = null) }
    }

    private suspend fun observe(transport: AgentTransport, epoch: Long) {
        var failures = 0
        while (currentCoroutineContext().isActive && epoch == generation) {
            update(epoch) { it.copy(phase = if (failures == 0) AgentConnectionPhase.Connecting else AgentConnectionPhase.Reconnecting,
                failure = null, lastEventSequence = null) }
            try {
                val health = transport.getHealth()
                if (health.protocolVersion != AgentProtocolHeaders.PROTOCOL_VERSION) {
                    update(epoch) { it.copy(phase = AgentConnectionPhase.Incompatible, health = health,
                        status = null, failure = AgentConnectionFailure.Protocol) }; return
                }
                val status = transport.getStatus()
                val modern = health.capabilities?.contains("station-session") == true
                val session = if (modern) transport.getSession() else null
                val settings = if (modern) transport.getSettings() else null
                update(epoch) { it.copy(phase = AgentConnectionPhase.Online, health = health,
                    status = status, settings = settings, failure = null,
                    statusResyncCount = it.statusResyncCount + if (failures > 0) 1 else 0) }
                if (session != null) applySession(epoch, session)
                failures = 0
                coroutineScope {
                    if (modern) launch {
                        var iteration = 0
                        while (isActive) {
                            delay(750)
                            val nextSession = transport.getSession()
                            if (state.value.settings?.stationProfileId != nextSession.stationProfileId) {
                                val nextSettings = transport.getSettings()
                                update(epoch) { it.copy(settings = nextSettings) }
                            }
                            applySession(epoch, nextSession)
                            if (++iteration % 3 == 0) {
                                val freshStatus = transport.getStatus()
                                val handoff = transport.getHandoff()
                                update(epoch) { it.copy(status = newerStatus(it.status, freshStatus), handoff = handoff) }
                                claim?.let { ticket ->
                                    if (handoff?.state == "Approved") {
                                        val result = transport.claimHandoff(ticket)
                                        result.lease?.let { acquired -> setLease(epoch, transport, acquired) }
                                        claim = null
                                        update(epoch) { it.copy(handoffRequested = false) }
                                    } else if (handoff == null || handoff.state in setOf("Denied", "Expired", "Claimed")) {
                                        claim = null; update(epoch) { it.copy(handoffRequested = false) }
                                    }
                                }
                            }
                        }
                    }
                    transport.events().collect { applyEvent(transport, epoch, it) }
                    throw IOException("Event stream closed.")
                }
            } catch (cancelled: CancellationException) { throw cancelled
            } catch (exception: Exception) {
                if (epoch != generation) return
                stopSound()
                failures++
                renewalJob?.cancel()
                val held = lease
                lease = null; claim = null
                if (held != null) scope.launch { try { transport.releaseLease(held) } catch (_: Exception) { } }
                update(epoch) { it.copy(phase = AgentConnectionPhase.Reconnecting, failure = classifyFailure(exception),
                    hasControl = false, handoffRequested = false, lastEventSequence = null, audioVisualization = null, reception = null) }
                delay(backoffPolicy.delayMillis(failures))
            }
        }
    }

    private suspend fun applyEvent(transport: AgentTransport, epoch: Long, event: AgentEventDto) {
        val before = state.value
        val gap = before.lastEventSequence?.let { event.sequence != it + 1 } ?: false
        val status = if (gap || event.statusRevision > (before.status?.revision ?: -1)) {
            transport.getStatus().also { update(epoch) { old -> old.copy(statusResyncCount = old.statusResyncCount + 1) } }
        } else before.status
        val decoded = event.decodedCw?.takeIf { event.type == "CwDecoded" && it.confidence >= .65 }
        update(epoch) { old -> old.copy(status = newerStatus(old.status, status),
            receivedCw = if (decoded == null) old.receivedCw else (old.receivedCw + ReceivedCw(event.sequence,
                event.timestampUtc, decoded.text, decoded.wordsPerMinute, decoded.toneFrequencyHz, decoded.radioFrequencyHz)).takeLast(100),
            audioVisualization = event.audioVisualization ?: old.audioVisualization,
            reception = event.cwReception ?: old.reception,
            uncertainCw = if (decoded != null) null else event.uncertainCw ?: old.uncertainCw,
            lastEventSequence = event.sequence, failure = null) }
    }

    private fun applySession(epoch: Long, value: StationSessionDto, savedDraft: String? = null) {
        if (epoch != generation) return
        val key = "draft:${state.value.nodeId}:${state.value.settings?.serverId.orEmpty()}:${value.stationProfileId}"
        if (draftKey != key) {
            draftKey = key
            val restored = draftStore.read(key)
            update(epoch) { it.copy(draft = restored ?: value.draftText, draftDirty = restored != null, draftConflict = false) }
        }
        state.value.nodeId?.let { draftStore.write("context:" + it, key) }
        update(epoch) { old ->
            if (old.session?.stationProfileId == value.stationProfileId && (old.session?.revision ?: -1) > value.revision) old
            else {
                val dirty = old.draftDirty && (savedDraft == null || savedDraft != old.draft)
                old.copy(session = value, sessionUpdatedAtNanos = nanoTime(),
                    draft = if (dirty) old.draft else value.draftText, draftDirty = dirty,
                    draftConflict = dirty && (old.draftConflict || old.session?.draftText != value.draftText) && old.draft != value.draftText)
            }
        }
        if (epoch == generation && !state.value.draftDirty) draftKey?.let { draftStore.write(it, null) }
    }
    private fun update(epoch: Long, change: (AgentSessionState) -> AgentSessionState) {
        if (epoch == generation) mutableState.update(change)
        if (epoch == generation && state.value.soundEnabled && state.value.status?.audio?.isMonitoring != true) stopSound()
    }
    private fun newerStatus(current: AgentStatusDto?, received: AgentStatusDto?): AgentStatusDto? =
        if ((current?.revision ?: -1) > (received?.revision ?: -1)) current else received
    fun editDraft(text: String) {
        val value = text.take(120)
        mutableState.update { it.copy(draft = value, draftDirty = value != it.session?.draftText, draftConflict = false) }
        draftKey?.let { draftStore.write(it, if (state.value.draftDirty) value else null) }
    }
    fun discardDraft() {
        mutableState.update { it.copy(draft = it.session?.draftText.orEmpty(), draftDirty = false, draftConflict = false) }
        draftKey?.let { draftStore.write(it, null) }
    }
    fun clearActionFailure() { mutableState.update { it.copy(actionFailure = null, stopConfirmed = false) } }

    fun takeControl() = command { transport, epoch ->
        setLease(epoch, transport, transport.acquireLease("CWCopilot Android"))
    }
    private fun setLease(epoch: Long, transport: AgentTransport, response: OperatorLeaseResponseDto) {
        if (epoch != generation) return
        lease = response.leaseToken
        update(epoch) { it.copy(hasControl = true) }
        renewalJob?.cancel()
        renewalJob = scope.launch {
            try {
                while (isActive && epoch == generation) {
                    delay(10_000)
                    val held = lease ?: return@launch
                    transport.renewLease(held)
                }
            } catch (cancelled: CancellationException) { throw cancelled
            } catch (_: Exception) { if (epoch == generation) lease = null; update(epoch) { it.copy(hasControl = false, actionFailure = StationActionFailure.Unauthorized) } }
        }
    }
    fun releaseControl() = command { transport, epoch ->
        val held = lease ?: return@command
        transport.releaseLease(held)
        renewalJob?.cancel(); lease = null
        update(epoch) { it.copy(hasControl = false) }
    }
    fun requestControl() = command { transport, epoch ->
        val ticket = transport.requestHandoff("CWCopilot Android")
        if (epoch == generation) claim = ticket.claimToken
        update(epoch) { it.copy(handoff = ticket.handoff, handoffRequested = true) }
    }
    fun resolveControl(approve: Boolean) = command { transport, epoch ->
        val id = state.value.handoff?.requestId ?: return@command
        val result = transport.resolveHandoff(requireLease(), id, approve)
        if (approve) { renewalJob?.cancel(); lease = null }
        update(epoch) { it.copy(handoff = result, hasControl = if (approve) false else it.hasControl) }
    }
    fun saveDraft() = updateSession(draftText = state.value.draft)
    fun changeMode(mode: String) = command { transport, epoch ->
        require(mode in setOf("Manual", "SemiAutomatic", "QsoRobot", "AiRobot"))
        if (state.value.automationRunning) {
            applySession(epoch, transport.pauseSession(false))
            withTimeout(75_000) {
                while (state.value.automationRunning) {
                    delay(500)
                    applySession(epoch, transport.getSession())
                }
            }
            setLease(epoch, transport, transport.acquireLease("CWCopilot Android"))
        }
        val current = transport.getSession()
        applySession(epoch, transport.updateSession(requireLease(), UpdateSessionDto(current.revision, mode)))
    }
    fun prepareCq() = updateSession(prepareCq = true)
    fun resetQso() = updateSession(resetQso = true)
    fun reply(sequence: Long) = updateSession(selectedReceiveSequence = sequence)
    private fun updateSession(mode: String? = null, draftText: String? = null, prepareCq: Boolean = false,
        resetQso: Boolean = false, selectedReceiveSequence: Long? = null) = command { transport, epoch ->
        val current = state.value.session ?: throw AgentProtocolException("Session unavailable.")
        val result = transport.updateSession(requireLease(), UpdateSessionDto(current.revision, mode ?: current.mode,
            draftText, prepareCq, resetQso, selectedReceiveSequence))
        applySession(epoch, result, draftText)
    }
    fun startRobot(settings: StationAutomationDto) = command(transmitting = true) { transport, epoch ->
        val current = state.value.session ?: throw AgentProtocolException("Session unavailable.")
        val result = transport.startSession(requireLease(), StartSessionDto(current.revision, current.mode, settings, true))
        if (epoch == generation) { renewalJob?.cancel(); lease = null }
        update(epoch) { it.copy(hasControl = false) }
        applySession(epoch, result)
    }
    fun pauseRobot(afterCurrentQso: Boolean) = command { transport, epoch -> applySession(epoch, transport.pauseSession(afterCurrentQso)) }
    fun recoverSession() = command { transport, epoch ->
        applySession(epoch, transport.recoverSession(requireLease(), checkNotNull(state.value.session).revision))
    }
    fun startReceive(frequencyHz: Long) = command { transport, epoch ->
        val result = transport.startReceive(ConfigureReceiveRequestDto(frequencyHz, "Cw"), lease)
        update(epoch) { it.copy(status = result) }
    }
    fun sendCw(text: String, wordsPerMinute: Int, frequencyHz: Long, power: Int) = command(transmitting = true) { transport, epoch ->
        require(text.isNotBlank() && text.length <= 120)
        val held = requireLease()
        val current = checkNotNull(state.value.session)
        if (current.draftText != text) applySession(epoch, transport.updateSession(held,
            UpdateSessionDto(current.revision, current.mode, text)), text)
        try {
            var ready = transport.getStatus()
            update(epoch) { it.copy(status = newerStatus(it.status, ready)) }
            check(ready.activity !in setOf("Faulted", "Stopping") && ready.radio.connectionState != "Faulted" && !ready.radio.isTransmitting)
            if (ready.radio.connectionState != "Connected") ready = transport.connectRadio(held)
            update(epoch) { it.copy(status = newerStatus(it.status, ready)) }
            check(ready.radio.connectionState == "Connected" && ready.activity !in setOf("Faulted", "Stopping") && !ready.radio.isTransmitting)
        } catch (cancelled: CancellationException) { throw cancelled
        } catch (failure: Exception) {
            if (failure is AgentHttpException && failure.statusCode in setOf(401, 403)) throw failure
            throw RadioPreparationFailure()
        }
        currentCoroutineContext().ensureActive()
        val result = transport.sendCw(held, SendCwRequestDto(text, wordsPerMinute, frequencyHz, power, "CW_SEND_AUTHORIZED"))
        if (!result.accepted || !result.radioStateRestored) throw AgentProtocolException("Transmission is not confirmed.")
        val receiveOff = result.receptionReady == false
        if (receiveOff) update(epoch) { it.copy(actionFailure = StationActionFailure.TransmittedReceiveOff) }
        try {
            val freshStatus = transport.getStatus()
            update(epoch) { it.copy(status = newerStatus(it.status, freshStatus)) }
            applySession(epoch, transport.getSession())
        } catch (cancelled: CancellationException) { throw cancelled
        } catch (_: Exception) {
            // Подтверждённый TX нельзя превращать в неопределённый результат из-за следующего запроса.
            if (!receiveOff) throw ConfirmedTransmissionRefreshFailure()
        }
    }
    fun loadLogbook() = command { transport, epoch ->
        val logbook = transport.getLogbook()
        update(epoch) { it.copy(logbook = logbook) }
    }

    fun stopRadio() {
        val transport = currentTransport ?: return
        if (state.value.stopping) return
        val epoch = generation
        ++commandSequence
        commandJob?.cancel()
        update(epoch) { it.copy(stopping = true, busy = false, stopConfirmed = false, actionFailure = null) }
        scope.launch {
            try {
                val result = transport.stopRadio()
                update(epoch) { it.copy(stopConfirmed = result.accepted, actionFailure = if (result.accepted) null else StationActionFailure.StopUnconfirmed) }
            } catch (cancelled: CancellationException) { throw cancelled
            } catch (_: Exception) { update(epoch) { it.copy(actionFailure = StationActionFailure.StopUnconfirmed) }
            } finally { update(epoch) { it.copy(stopping = false) } }
        }
    }
    private fun requireLease(): String = lease ?: throw AgentHttpException(401)
    private fun command(transmitting: Boolean = false, action: suspend (AgentTransport, Long) -> Unit) {
        val transport = currentTransport ?: return
        if (state.value.busy || state.value.stopping || !state.value.online) return
        val epoch = generation
        val commandId = ++commandSequence
        update(epoch) { it.copy(busy = true, actionFailure = null, stopConfirmed = false) }
        commandJob = scope.launch {
            try { action(transport, epoch)
            } catch (cancelled: CancellationException) { throw cancelled
            } catch (exception: Exception) {
                val error = when {
                    exception is RadioPreparationFailure -> StationActionFailure.RadioPreparation
                    exception is AgentHttpException && exception.code == "receive_not_ready" -> StationActionFailure.RadioPreparation
                    exception is ConfirmedTransmissionRefreshFailure -> StationActionFailure.Network
                    exception is AgentHttpException && exception.statusCode == 409 -> StationActionFailure.Conflict
                    exception is AgentHttpException && exception.statusCode in listOf(401, 403) -> StationActionFailure.Unauthorized
                    transmitting && (exception is IOException || exception is AgentProtocolException || exception is AgentHttpException && exception.statusCode >= 500) -> StationActionFailure.UncertainTransmit
                    exception is IOException -> StationActionFailure.Network
                    else -> StationActionFailure.Rejected
                }
                update(epoch) { it.copy(actionFailure = error) }
                if (error == StationActionFailure.Unauthorized && epoch == generation) { lease = null; renewalJob?.cancel(); update(epoch) { it.copy(hasControl = false) } }
                if (error == StationActionFailure.Conflict) try { applySession(epoch, transport.getSession()) } catch (_: Exception) { }
            } finally { if (commandId == commandSequence) update(epoch) { it.copy(busy = false) } }
        }
    }
}

private fun classifyFailure(exception: Exception): AgentConnectionFailure = when (exception) {
    is AgentHttpException -> when (exception.statusCode) {
        401 -> AgentConnectionFailure.Unauthorized
        403 -> AgentConnectionFailure.Forbidden
        in 500..599 -> AgentConnectionFailure.Server
        else -> AgentConnectionFailure.Protocol
    }
    is IOException -> AgentConnectionFailure.Network
    else -> AgentConnectionFailure.Protocol
}
class ReconnectBackoffPolicy(private val random: Random = Random.Default) {
    fun delayMillis(failureCount: Int): Long = (DelaysSeconds[(failureCount - 1).coerceIn(0, DelaysSeconds.lastIndex)] *
        1_000L * (0.9 + random.nextDouble() * .2)).roundToLong()
    private companion object { val DelaysSeconds = intArrayOf(1, 2, 5, 10, 30) }
}
