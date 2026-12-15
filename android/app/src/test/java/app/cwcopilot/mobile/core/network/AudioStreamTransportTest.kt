package app.cwcopilot.mobile.core.network

import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.flow.first
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import okhttp3.Headers.Companion.headersOf
import org.junit.Assert.*
import org.junit.Test

class AudioStreamTransportTest {
    @Test fun audioUsesASeparateExplicitStreamWithTheSameCredential() = runBlocking {
        MockWebServer().use { server ->
            server.enqueue(MockResponse(headers = headersOf("Content-Type", "application/x-ndjson"), body =
                """{"sequence":1,"timestampUtc":"2026-01-01T00:00:00Z","sampleRate":16000,"channels":1,"pcm16":"AAAAAA==","discontinuity":false}
"""))
            server.start()
            val client = OkHttpAgentTransport(server.url("/").toString().trimEnd('/'), "synthetic-token", "synthetic-client")
            val frame = client.audio().first()
            assertEquals(1L,frame.sequence)
            val request = server.takeRequest()
            assertEquals("/api/v1/audio/stream",request.url.encodedPath)
            assertEquals("synthetic-token",request.headers[AgentProtocolHeaders.ACCESS_TOKEN])
            assertEquals(1,server.requestCount)
        }
    }
    @Test fun unsupportedAudioFormatIsRejectedInsteadOfBeingPlayed() = runBlocking {
        MockWebServer().use { server ->
            server.enqueue(MockResponse(body = """{"sequence":1,"timestampUtc":"2026-01-01T00:00:00Z","sampleRate":48000,"channels":2,"pcm16":"AAAAAA=="}
"""));server.start()
            val client=OkHttpAgentTransport(server.url("/").toString().trimEnd('/'),null,"synthetic-client")
            val failure=runCatching { client.audio().first() }.exceptionOrNull()
            assertTrue(failure is AgentProtocolException)
        }
    }
}
