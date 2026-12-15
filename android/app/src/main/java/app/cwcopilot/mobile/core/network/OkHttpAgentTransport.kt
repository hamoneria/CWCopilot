package app.cwcopilot.mobile.core.network

import app.cwcopilot.mobile.core.network.dto.*
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.flow.buffer
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.Json
import okhttp3.*
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.sse.EventSource
import okhttp3.sse.EventSourceListener
import okhttp3.sse.EventSources
import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

class OkHttpAgentTransport(
    private val origin: String,
    private val accessToken: String?,
    private val clientInstanceId: String,
    private val json: Json = AgentJson.format,
    private val commandClient: OkHttpClient = defaultCommandClient(),
    private val eventClient: OkHttpClient = defaultEventClient(),
) : AgentTransport {
    private val priorityClient = commandClient.newBuilder().dispatcher(Dispatcher()).build()
    private val audioClient = eventClient.newBuilder().dispatcher(Dispatcher()).readTimeout(3, TimeUnit.SECONDS).build()
    override suspend fun getHealth(): AgentHealthDto = get("health")
    override suspend fun getStatus(): AgentStatusDto = get("status")
    override suspend fun getSession(): StationSessionDto = get("session")
    override suspend fun getSettings(): AgentSettingsDto = get("settings")
    override suspend fun getLogbook(): AgentLogbookDto = get("logbook?limit=100")
    override suspend fun getHandoff(): OperatorHandoffSummaryDto? {
        // ASP.NET возвращает пустое HTTP 200, когда запросов на управление нет.
        val body = exchange(request("operator/handoff").get().build())
        return if (body.isBlank()) null else decode(body)
    }
    override suspend fun updateSession(lease: String, request: UpdateSessionDto): StationSessionDto =
        send("session", json.encodeToString(request), lease, "PUT")
    override suspend fun startSession(lease: String, request: StartSessionDto): StationSessionDto =
        send("session/start", json.encodeToString(request), lease)
    override suspend fun pauseSession(afterCurrentQso: Boolean): StationSessionDto =
        send("session/pause", json.encodeToString(PauseSessionDto(afterCurrentQso)))
    override suspend fun recoverSession(lease: String, revision: Long): StationSessionDto =
        send("session/recover", json.encodeToString(RecoverSessionDto(revision)), lease)
    override suspend fun acquireLease(clientName: String): OperatorLeaseResponseDto =
        send("operator/lease", json.encodeToString(AcquireOperatorLeaseRequestDto(clientName)))
    override suspend fun renewLease(lease: String): OperatorLeaseResponseDto =
        send("operator/lease/renew", json.encodeToString(RenewOperatorLeaseRequestDto()), lease)
    override suspend fun releaseLease(lease: String) {
        exchange(request("operator/lease", lease).delete().build())
    }
    override suspend fun requestHandoff(clientName: String): OperatorHandoffTicketDto =
        send("operator/handoff", json.encodeToString(RequestOperatorHandoffRequestDto(clientName)))
    override suspend fun resolveHandoff(lease: String, requestId: String, approve: Boolean): OperatorHandoffSummaryDto =
        send("operator/handoff/" + if (approve) "approve" else "deny",
            json.encodeToString(ResolveOperatorHandoffRequestDto(requestId)), lease)
    override suspend fun claimHandoff(claim: String): OperatorHandoffClaimResponseDto =
        decode(exchange(request("operator/handoff/claim").header(AgentProtocolHeaders.HANDOFF_CLAIM, claim)
            .post("{}".toRequestBody(JsonMediaType)).build()))
    override suspend fun startReceive(configuration: ConfigureReceiveRequestDto, lease: String?): AgentStatusDto {
        if (lease == null) return send("radio/receive/start", json.encodeToString(configuration))
        connectRadio(lease)
        send<AgentStatusDto>("radio/receive/configure", json.encodeToString(configuration), lease)
        return send("audio/monitor/start", "{}", lease)
    }
    override suspend fun connectRadio(lease: String): AgentStatusDto = send("radio/connect", "{}", lease)
    override suspend fun sendCw(lease: String, request: SendCwRequestDto): SendCwResponseDto =
        send("radio/cw/send", json.encodeToString(request), lease, timeoutSeconds = 60)
    // Отдельный вызов не ждёт mutex/завершения передачи или других команд клиента.
    override suspend fun stopRadio(): StopResponseDto = decode(exchange(
        request("control/stop").post("{}".toRequestBody(JsonMediaType)).build(), priority = true))

    override fun events(): Flow<AgentEventDto> = callbackFlow {
        val source = EventSources.createFactory(eventClient).newEventSource(
            request("events?features=live-cw").get().build(),
            object : EventSourceListener() {
                override fun onEvent(eventSource: EventSource, id: String?, type: String?, data: String) {
                    try {
                        if (trySend(json.decodeFromString<AgentEventDto>(data)).isFailure) {
                            close(AgentProtocolException("Event buffer overflow; a full resync is required."))
                            eventSource.cancel()
                        }
                    } catch (_: SerializationException) {
                        close(AgentProtocolException("Agent SSE event is not valid protocol JSON."))
                        eventSource.cancel()
                    }
                }
                override fun onClosed(eventSource: EventSource) { close() }
                override fun onFailure(eventSource: EventSource, t: Throwable?, response: Response?) {
                    close(if (response != null) AgentHttpException(response.code) else t ?: IOException("Event stream closed."))
                }
            },
        )
        awaitClose { source.cancel() }
    }

    override fun audio(): Flow<AgentAudioPcmDto> = callbackFlow {
        val call = audioClient.newCall(request("audio/stream").get().build())
        call.enqueue(object : Callback {
            override fun onFailure(call: Call, e: IOException) { close(e) }
            override fun onResponse(call: Call, response: Response) {
                try { response.use {
                    if (!response.isSuccessful) throw AgentHttpException(response.code)
                    val source = response.body.source()
                    while (!call.isCanceled() && !source.exhausted()) {
                        val frame = json.decodeFromString<AgentAudioPcmDto>(source.readUtf8LineStrict(128000))
                        if (frame.sampleRate != 16000 || frame.channels != 1 || frame.pcm16.length > 85336) throw AgentProtocolException("Invalid audio frame")
                        if (trySend(frame).isFailure) break
                    }
                    close()
                }} catch (failure: Exception) { close(failure) }
            }
        })
        awaitClose { call.cancel() }
    }.buffer(2, BufferOverflow.DROP_OLDEST)

    private suspend inline fun <reified T> get(path: String): T =
        decode(exchange(request(path).get().build()))
    private suspend inline fun <reified T> send(
        path: String, body: String, lease: String? = null, method: String = "POST", timeoutSeconds: Long = 15,
    ): T = decode(exchange(request(path, lease).method(method, body.toRequestBody(JsonMediaType)).build(), timeoutSeconds))
    private inline fun <reified T> decode(body: String): T = try {
        json.decodeFromString<T>(body)
    } catch (_: SerializationException) {
        throw AgentProtocolException("Agent response is not valid protocol JSON.")
    }

    private suspend fun exchange(request: Request, timeoutSeconds: Long = 15, priority: Boolean = false): String =
        suspendCancellableCoroutine { continuation ->
            val call = (if (priority) priorityClient else commandClient).newCall(request)
            call.timeout().timeout(timeoutSeconds, TimeUnit.SECONDS)
            continuation.invokeOnCancellation { call.cancel() }
            call.enqueue(object : Callback {
                override fun onFailure(call: Call, e: IOException) {
                    if (continuation.isActive) continuation.resumeWithException(e)
                }
                override fun onResponse(call: Call, response: Response) {
                    try {
                        response.use {
                            val body = response.body.string()
                            if (!response.isSuccessful) {
                                val error = runCatching { json.decodeFromString<AgentErrorDto>(body) }.getOrNull()
                                throw AgentHttpException(response.code, error?.code ?: error?.error?.takeIf { it.matches(Regex("[a-z_]+")) })
                            }
                            if (continuation.isActive) continuation.resume(body)
                        }
                    } catch (exception: Exception) {
                        if (continuation.isActive) continuation.resumeWithException(exception)
                    }
                }
            })
        }

    private fun request(path: String, lease: String? = null): Request.Builder =
        Request.Builder().url("$origin/api/v1/$path")
            .header(AgentProtocolHeaders.CLIENT_INSTANCE, clientInstanceId)
            .apply {
                if (!accessToken.isNullOrBlank()) header(AgentProtocolHeaders.ACCESS_TOKEN, accessToken)
                if (!lease.isNullOrBlank()) header(AgentProtocolHeaders.LEASE, lease)
            }

    companion object {
        private val JsonMediaType = "application/json; charset=utf-8".toMediaType()
        fun defaultCommandClient(): OkHttpClient = OkHttpClient.Builder()
            .retryOnConnectionFailure(false).followRedirects(false).followSslRedirects(false)
            .connectTimeout(5, TimeUnit.SECONDS).readTimeout(65, TimeUnit.SECONDS)
            .callTimeout(15, TimeUnit.SECONDS).build()
        fun defaultEventClient(): OkHttpClient = OkHttpClient.Builder()
            .retryOnConnectionFailure(false).followRedirects(false).followSslRedirects(false)
            .connectTimeout(5, TimeUnit.SECONDS).readTimeout(0, TimeUnit.MILLISECONDS)
            .callTimeout(0, TimeUnit.MILLISECONDS).build()
    }
}
