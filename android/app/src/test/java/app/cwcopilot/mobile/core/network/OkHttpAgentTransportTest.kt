package app.cwcopilot.mobile.core.network

import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.async
import kotlinx.coroutines.withTimeout
import app.cwcopilot.mobile.core.network.dto.SendCwRequestDto
import okhttp3.Response
import okhttp3.Protocol
import okhttp3.ResponseBody.Companion.toResponseBody
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.io.IOException
import org.junit.Assert.assertTrue
import kotlinx.serialization.json.Json
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import okhttp3.Headers.Companion.headersOf
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test

class OkHttpAgentTransportTest {
    @Test fun absentHandoffWithEmptyHttp200OrJsonNullDoesNotDisconnectObserver() = runBlocking {
        MockWebServer().use { server ->
            server.enqueue(MockResponse(body = "")); server.enqueue(MockResponse(body = "null")); server.start()
            val client = OkHttpAgentTransport(server.url("/").toString().trimEnd('/'), null, "synthetic-instance")
            assertEquals(null, client.getHandoff()); assertEquals(null, client.getHandoff())
            assertEquals(2, server.requestCount)
        }
    }
    @Test
    fun stopBypassesTheBusyCommandDispatcherAndSendDeclaresServerLogOwnership() = runBlocking {
        val transmitting = CountDownLatch(1)
        val finish = CountDownLatch(1)
        var sendBody = ""
        val commandClient = OkHttpAgentTransport.defaultCommandClient().newBuilder().addInterceptor { chain ->
            val request = chain.request()
            val body = if (request.url.encodedPath.endsWith("/control/stop")) {
                """{"accepted":true,"statusRevision":2,"timestampUtc":"2026-01-02T00:00:00Z"}"""
            } else {
                val buffer = okio.Buffer()
                request.body!!.writeTo(buffer)
                sendBody = buffer.readUtf8()
                transmitting.countDown()
                check(finish.await(5, TimeUnit.SECONDS))
                """{"accepted":true,"characterCount":7,"wordsPerMinute":20,"radioStateRestored":true,"completedAtUtc":"2026-01-02T00:00:00Z"}"""
            }
            Response.Builder().request(request).protocol(Protocol.HTTP_1_1).code(200).message("Synthetic")
                .body(body.toResponseBody()).build()
        }.build()
        commandClient.dispatcher.maxRequests = 1
        val transport = OkHttpAgentTransport("https://station.example.invalid", null, "synthetic-instance", commandClient = commandClient)
        val transmission = async { transport.sendCw("synthetic-lease", SendCwRequestDto("XX0TEST", 20, 14060000, 13, "CW_SEND_AUTHORIZED")) }
        kotlinx.coroutines.yield()
        assertTrue(transmitting.await(2, TimeUnit.SECONDS))
        try {
            val stopped = withTimeout(2_000) { transport.stopRadio() }
            assertTrue(stopped.accepted)
            assertTrue(sendBody.contains("\"stationOwnsQsoLogging\":true"))
        } finally { finish.countDown() }
        assertTrue(transmission.await().radioStateRestored)
    }

    @Test
    fun failedCommandIsNeverRetried() = runBlocking {
        var calls = 0
        val commands = OkHttpAgentTransport.defaultCommandClient().newBuilder().addInterceptor {
            calls++
            throw IOException("Synthetic connection failure")
        }.build()
        val transport = OkHttpAgentTransport("https://station.example.invalid", null, "synthetic-instance", commandClient = commands)
        try { transport.sendCw("synthetic-lease", SendCwRequestDto("XX0TEST", 20, 14060000, 13, "CW_SEND_AUTHORIZED")); error("Expected failure") }
        catch (_: IOException) { assertEquals(1, calls) }
    }

    @Test
    fun redirectCannotForwardStationCredentials() = runBlocking {
        MockWebServer().use { server ->
            server.enqueue(MockResponse(code = 302, headers = headersOf("Location", "https://unrelated.example.invalid/")))
            server.start()
            val transport = OkHttpAgentTransport(server.url("/").toString().removeSuffix("/"), "synthetic-secret", "synthetic-instance")
            try { transport.getHealth(); error("Expected redirect rejection") }
            catch (error: AgentHttpException) { assertEquals(302, error.statusCode) }
            assertEquals(1, server.requestCount)
        }
    }
    @Test
    fun healthRequestUsesHeadersAndNeverPlacesCredentialInUrl() = runBlocking {
        MockWebServer().use { server ->
            server.enqueue(MockResponse(body = readFixture("health-viewer.json")))
            server.start()
            val origin = server.url("/").toString().removeSuffix("/")
            val transport = OkHttpAgentTransport(
                origin = origin,
                accessToken = "synthetic-access-token",
                clientInstanceId = "android-synthetic-instance",
            )

            val health = transport.getHealth()
            val request = server.takeRequest()

            assertEquals("1.0", health.protocolVersion)
            assertEquals("/api/v1/health", request.url.encodedPath)
            assertEquals(
                "synthetic-access-token",
                request.headers[AgentProtocolHeaders.ACCESS_TOKEN],
            )
            assertEquals(
                "android-synthetic-instance",
                request.headers[AgentProtocolHeaders.CLIENT_INSTANCE],
            )
            assertFalse(request.url.toString().contains("synthetic-access-token"))
        }
    }

    @Test
    fun sseDataUsesStructuredEventContract() = runBlocking {
        MockWebServer().use { server ->
            val eventJson = Json.parseToJsonElement(
                readFixture("event-cw-decoded.json"),
            ).toString()
            server.enqueue(
                MockResponse(
                    headers = headersOf("Content-Type", "text/event-stream"),
                    body = "id: 21\nevent: CwDecoded\ndata: $eventJson\n\n",
                ),
            )
            server.start()
            val transport = OkHttpAgentTransport(
                origin = server.url("/").toString().removeSuffix("/"),
                accessToken = null,
                clientInstanceId = "android-synthetic-instance",
            )

            val event = transport.events().first()

            assertEquals("CwDecoded", event.type)
            assertEquals("cw.decoded", event.code)
            assertEquals("CQ CQ DE XX1TEST", event.decodedCw?.text)
        }
    }

    private fun readFixture(fileName: String): String =
        checkNotNull(javaClass.classLoader?.getResource(fileName)).readText()
}
