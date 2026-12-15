package app.cwcopilot.mobile.core.network

import app.cwcopilot.mobile.core.network.dto.*
import app.cwcopilot.mobile.core.data.*
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.flow.first
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.net.URI

class StationTrainingAcceptanceTest {
    @Test fun canonicalSessionControlTransmissionAndStopUseTheActualTrainingServer() = runBlocking {
        val origin = System.getProperty("cwcopilot.training.origin").orEmpty()
        assumeTrue("Requires an isolated product training profile", origin.isNotBlank())
        val uri = URI(origin)
        require(uri.host in setOf("127.0.0.1", "localhost", "::1"))
        val failureTrace = okhttp3.Interceptor { chain ->
            chain.proceed(chain.request()).also { response ->
                if (!response.isSuccessful) System.err.println("Synthetic HTTP failure: ${chain.request().method} ${chain.request().url.encodedPath} ${response.code}")
            }
        }
        val client = OkHttpAgentTransport(origin.removeSuffix("/"), null, "android-training-acceptance",
            commandClient = OkHttpAgentTransport.defaultCommandClient().newBuilder().addInterceptor(failureTrace).build(),
            eventClient = OkHttpAgentTransport.defaultEventClient().newBuilder().addInterceptor(failureTrace).build())
        val health = client.getHealth()
        val settings = client.getSettings()
        assertTrue("Fail closed: never transmit to a hardware station", settings.isTraining)
        assertTrue(health.capabilities.orEmpty().contains("simulation"))
        assertTrue(health.capabilities.orEmpty().contains("station-session"))
        val ownCallsign = settings.operator?.callsign.orEmpty()
        assertTrue("Only a synthetic operator is accepted", ownCallsign.matches(Regex("XX[0-9]TEST")))
        val manualText = "$ownCallsign K"
        client.stopRadio()
        client.getHandoff() // Пустой ответ штатного сервера означает отсутствие запроса, а не обрыв.
        client.startReceive(ConfigureReceiveRequestDto(14060000, "Cw"))
        assertTrue(client.getStatus().audio.isMonitoring)
        val audio = withTimeout(5000) { client.audio().first() }
        assertEquals(16000, audio.sampleRate)
        assertTrue(audio.pcm16.isNotEmpty())
        // Проверяем несколько циклов полного клиента: одна команда health не ловит сбой пустого handoff.
        val observerScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
        val audioFrames = java.util.concurrent.atomic.AtomicInteger()
        val observer = AgentSessionRepository(observerScope, AgentTransportFactory(), pcmSink = object : StationPcmSink {
            override fun play(bytes: ByteArray, volume: Float): Boolean { audioFrames.incrementAndGet(); return true }
            override fun reset() { }
        })
        try {
            observer.start(ConnectionNode("synthetic-observer", "Training", origin, true, rustDeskCompatibility = true), null, "android-continuous-observer")
            withTimeout(10_000) { observer.state.first { it.online } }
            val loss = observerScope.async { observer.state.first { !it.online } }
            observer.toggleSound()
            withTimeout(5_000) { while (audioFrames.get() < 5) delay(50) }
            delay(5_000)
            assertFalse("Observation must remain connected across handoff polling cycles", loss.isCompleted)
            assertTrue(observer.state.value.soundEnabled)
            assertFalse(observer.state.value.hasControl)
            observer.stopSound(); assertFalse(observer.state.value.soundEnabled)
            loss.cancel()
        } finally { observer.stop(); observerScope.cancel() }
        var lease = client.acquireLease("Synthetic Android acceptance").leaseToken
        try {
            var session = client.getSession()
            // Проверка PCM/SSE может оставить принятый CQ в общей учебной сессии.
            session = client.updateSession(lease,
                UpdateSessionDto(session.revision, "SemiAutomatic", prepareCq = true, resetQso = true))
            assertTrue(session.draftText.contains(ownCallsign))
            session = client.updateSession(lease, UpdateSessionDto(session.revision, "Manual", manualText))
            // Первый ручной вызов должен сам подготовить приём ответа, даже если его выключили.
            assertTrue(client.stopRadio().accepted)
            assertFalse(client.getStatus().audio.isMonitoring)
            if (client.getStatus().radio.connectionState != "Connected") client.connectRadio(lease)
            val response = client.sendCw(lease, SendCwRequestDto(manualText, 48, 14060000, 13, "CW_SEND_AUTHORIZED"))
            assertTrue(response.accepted)
            assertTrue(response.radioStateRestored)
            assertTrue("Manual send must leave the decoder listening for the reply", client.getStatus().audio.isMonitoring)
            assertTrue(withTimeout(5000) { client.audio().first() }.pcm16.isNotEmpty())
            session = client.getSession()
            assertTrue(session.history.any { !it.isReceived && it.confirmed && it.text == manualText })
            session = client.updateSession(lease, UpdateSessionDto(session.revision, "AiRobot"))
            assertEquals("AiRobot", session.mode)
            session = client.updateSession(lease, UpdateSessionDto(session.revision, "QsoRobot"))
            client.startSession(lease, StartSessionDto(session.revision, "QsoRobot",
                StationAutomationDto(14060000, wordsPerMinute = 48, sessionDurationSeconds = 60,
                    initiateCq = true, maximumCqCalls = 1, listenBeforeTransmitSeconds = 0), true))
            lease = ""
            withTimeout(15_000) { while (client.getSession().runState !in setOf("Starting", "Running")) delay(100) }
            assertTrue(client.stopRadio().accepted)
            withTimeout(15_000) { while (client.getSession().runState in setOf("Starting", "Running", "Pausing")) delay(100) }
            assertFalse(client.getStatus().radio.isTransmitting)
        } finally {
            client.stopRadio()
            if (lease.isNotBlank()) runCatching { client.releaseLease(lease) }
        }
    }
}
