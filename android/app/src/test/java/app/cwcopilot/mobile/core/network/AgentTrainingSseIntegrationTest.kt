package app.cwcopilot.mobile.core.network

import app.cwcopilot.mobile.core.network.dto.AgentEventDto
import app.cwcopilot.mobile.core.network.dto.ConfigureReceiveRequestDto
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.collect
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.net.URI

class AgentTrainingSseIntegrationTest {
    @Test
    fun trainingPcmProducesActualVisualizationAndDecodedSseEvents() = runBlocking {
        // Старое свойство оставлено только как совместимое имя адреса штатного продукта.
        val origin = (System.getProperty("cwcopilot.training.origin")
            ?: System.getProperty("cwcopilot.simulator.origin")).orEmpty().removeSuffix("/")
        assumeTrue("Требуется отдельный учебный профиль штатного продукта", origin.isNotBlank())
        val uri = URI(origin)
        require(uri.scheme == "http" && uri.host in setOf("127.0.0.1", "localhost", "::1") &&
            uri.port > 0 && uri.userInfo == null && uri.query == null && uri.fragment == null &&
            uri.path.isNullOrEmpty()) { "Приёмка разрешена только для локального учебного сервера" }
        val transport = OkHttpAgentTransport(origin, null, "android-training-sse")
        val health = transport.getHealth()
        val settings = transport.getSettings()
        // До любой изменяющей команды проверяем аппаратную изоляцию и синтетического оператора.
        assertTrue("Аппаратная станция запрещена", settings.isTraining)
        assertTrue(health.capabilities.orEmpty().contains("simulation"))
        assertEquals("1.0", health.protocolVersion)
        assertTrue(settings.operator?.callsign.orEmpty().matches(Regex("XX[0-9]TEST")))
        assertFalse(transport.getStatus().radio.isTransmitting)

        transport.stopRadio()
        val lease = transport.acquireLease("Synthetic Android SSE").leaseToken
        val events = Channel<AgentEventDto>(Channel.UNLIMITED)
        val collection = launch { transport.events().collect { events.send(it) } }
        val http = OkHttpClient()
        fun scenarioRequest(method: String) = Request.Builder()
            .url("$origin/training/v1/scenarios")
            .header(AgentProtocolHeaders.CLIENT_INSTANCE, "android-training-sse")
            .header(AgentProtocolHeaders.LEASE, lease)
            .method(method, if (method == "POST")
                """{"scenarioId":"clean","frequencyHz":14060000,"seed":1,"wordsPerMinute":24}"""
                    .toRequestBody("application/json".toMediaType()) else null).build()
        try {
            transport.startReceive(ConfigureReceiveRequestDto(14060000, "Cw"), lease)
            withTimeout(10_000) {
                while (events.receive().type != "AudioVisualizationUpdated") { /* Подписка уже получает PCM-визуализацию. */ }
            }
            http.newCall(scenarioRequest("POST")).execute().use { response ->
                check(response.isSuccessful) { "Учебная комната отклонила штатный сценарий PCM" }
            }
            val decoded = withTimeout(25_000) {
                var event: AgentEventDto
                do { event = events.receive() } while (event.type != "CwDecoded")
                event
            }
            assertEquals("CQ DE XX0TEST K", decoded.decodedCw?.text)
        } finally {
            collection.cancelAndJoin()
            events.close()
            runCatching { http.newCall(scenarioRequest("DELETE")).execute().close() }
            try { transport.stopRadio() } finally { transport.releaseLease(lease) }
            http.dispatcher.executorService.shutdown()
            http.connectionPool.evictAll()
        }
    }
}
