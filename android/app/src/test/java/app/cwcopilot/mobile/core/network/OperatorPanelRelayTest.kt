package app.cwcopilot.mobile.core.network

import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.Response
import okhttp3.ResponseBody.Companion.toResponseBody
import okhttp3.RequestBody.Companion.toRequestBody
import org.junit.Assert.*
import org.junit.Test
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread

class OperatorPanelRelayTest {
    private fun response(request: Request, body: String, code: Int = 200): Response.Builder = Response.Builder()
        .request(request).protocol(Protocol.HTTP_1_1).code(code).message("Synthetic").body(body.toResponseBody())
    @Test fun panelForwardsOnlyBrowserSuppliedCredentialsAndPreservesBody() {
        val received = AtomicReference<Request>()
        var sentBody = ""
        val client = OkHttpClient.Builder().addInterceptor { chain ->
            received.set(chain.request())
            val buffer = okio.Buffer(); chain.request().body!!.writeTo(buffer); sentBody = buffer.readUtf8()
            response(chain.request(), "{\"saved\":true}").header("Content-Type", "application/json").build()
        }.build()
        OperatorPanelRelay("http://station.example.invalid", client).use { relay ->
            OkHttpClient().newCall(Request.Builder().url(relay.origin + "/api/v1/ai/settings")
                .header("Origin", relay.origin).header("X-CWCopilot-Browser", "1")
                .header("X-CWCopilot-Access-Token", "synthetic-only").put("{\"style\":\"formal\"}".toRequestBody()).build()).execute().use {
                assertEquals(200, it.code); assertTrue(it.body.string().contains("saved"))
            }
            assertEquals("/api/v1/ai/settings", received.get().url.encodedPath)
            assertEquals("synthetic-only", received.get().header("X-CWCopilot-Access-Token"))
            assertEquals("http://station.example.invalid", received.get().header("Origin"))
            assertEquals("{\"style\":\"formal\"}", sentBody)
        }
    }
    @Test fun foreignOriginHostCrossSiteAndUnmarkedApiCannotReachStation() {
        val calls = AtomicInteger()
        val client = OkHttpClient.Builder().addInterceptor { calls.incrementAndGet(); response(it.request(), "").build() }.build()
        OperatorPanelRelay("http://station.example.invalid", client).use { relay ->
            val invalid = listOf(mapOf("Origin" to "https://unrelated.example.invalid"),
                mapOf("Host" to "rebound.example.invalid"), mapOf("Sec-Fetch-Site" to "cross-site"),
                mapOf("X-CWCopilot-Browser" to "0"))
            for (headers in invalid) {
                val request = Request.Builder().url(relay.origin + "/api/v1/status").header("X-CWCopilot-Browser", "1")
                headers.forEach { (name, value) -> request.header(name, value) }
                OkHttpClient().newCall(request.build()).execute().use { assertEquals(403, it.code) }
            }
            assertEquals(0, calls.get())
        }
    }
    @Test fun publicPanelDoesNotAcquireNativeClientPrivileges() {
        val received = AtomicReference<Request>()
        val client = OkHttpClient.Builder().addInterceptor { received.set(it.request()); response(it.request(), "panel").build() }.build()
        OperatorPanelRelay("http://station.example.invalid", client).use { relay ->
            OkHttpClient().newCall(Request.Builder().url(relay.origin + "/operator/").build()).execute().use { assertEquals("panel", it.body.string()) }
            assertNull(received.get().header("X-CWCopilot-Access-Token"))
        }
    }
    @Test fun confirmedCwUsesFullTransmitTimeoutWhileStopKeepsItsIndependentShortRequest() {
        val timeouts = java.util.concurrent.ConcurrentHashMap<String, Int>()
        val transmitting = java.util.concurrent.CountDownLatch(1)
        val finishTransmit = java.util.concurrent.CountDownLatch(1)
        val transmittedCode = AtomicInteger()
        val client = OkHttpClient.Builder().addInterceptor { chain ->
            timeouts[chain.request().url.encodedPath] = chain.readTimeoutMillis()
            if (chain.request().url.encodedPath == "/api/v1/radio/cw/send") {
                transmitting.countDown()
                check(finishTransmit.await(5, java.util.concurrent.TimeUnit.SECONDS))
            }
            response(chain.request(), "{}").build()
        }.build()
        OperatorPanelRelay("http://station.example.invalid", client).use { relay ->
            val transmission = thread {
                OkHttpClient().newCall(Request.Builder().url(relay.origin + "/api/v1/radio/cw/send")
                    .header("X-CWCopilot-Browser", "1").post("{}".toRequestBody()).build()).execute().use { transmittedCode.set(it.code) }
            }
            try {
                assertTrue(transmitting.await(2, java.util.concurrent.TimeUnit.SECONDS))
                for (path in listOf("/api/v1/stop", "/api/v1/status")) {
                    OkHttpClient.Builder().callTimeout(2, java.util.concurrent.TimeUnit.SECONDS).build()
                        .newCall(Request.Builder().url(relay.origin + path)
                            .header("X-CWCopilot-Browser", "1").post("{}".toRequestBody()).build()).execute().use {
                            assertEquals(200, it.code)
                        }
                }
            } finally { finishTransmit.countDown(); transmission.join(2000) }
            assertEquals(200, transmittedCode.get())
            assertEquals(60_000, timeouts["/api/v1/radio/cw/send"])
            assertEquals(35_000, timeouts["/api/v1/stop"])
            assertEquals(35_000, timeouts["/api/v1/status"])
        }
    }
    @Test fun disconnectAndConcurrentCloseReleaseAllConnectionsWithoutReplay() {
        val attempts = AtomicInteger()
        val entered = java.util.concurrent.CountDownLatch(3)
        val finish = java.util.concurrent.CountDownLatch(1)
        val upstream = OkHttpClient.Builder().addInterceptor {
            attempts.incrementAndGet()
            entered.countDown()
            finish.await(5, java.util.concurrent.TimeUnit.SECONDS)
            throw java.io.IOException("Synthetic disconnect")
        }.build()
        val relay = OperatorPanelRelay("http://station.example.invalid", upstream)
        val port = java.net.URI(relay.origin).port
        val clients = mutableListOf<Socket>()
        try {
            repeat(3) {
                val socket = Socket("127.0.0.1", port).apply { soTimeout = 3000 }
                clients.add(socket)
                socket.getOutputStream().write(("POST /api/v1/radio/cw/send HTTP/1.1\r\n" +
                    "Host: 127.0.0.1:${port}\r\nX-CWCopilot-Browser: 1\r\nContent-Length: 0\r\n\r\n").toByteArray())
            }
            assertTrue(entered.await(5, java.util.concurrent.TimeUnit.SECONDS))
            clients.first().close()
            finish.countDown()
            assertEquals(-1, clients[1].getInputStream().read())
            val pending = Socket("127.0.0.1", port).apply { soTimeout = 3000 }
            clients.add(pending)
            val closing = thread { relay.close() }
            relay.close()
            closing.join(3000)
            assertFalse(closing.isAlive)
            for (socket in clients.drop(2)) {
                try { assertEquals(-1, socket.getInputStream().read()) }
                catch (_: java.net.SocketException) { /* Допустим и TCP reset при закрытии. */ }
            }
            assertEquals(3, attempts.get())
            assertThrows(java.net.ConnectException::class.java) { Socket("127.0.0.1", port).close() }
        } finally {
            finish.countDown()
            relay.close()
            clients.forEach { it.close() }
        }
    }

    @Test fun upstreamRedirectNeverLeavesSelectedStation() {
        val calls = AtomicInteger()
        val client = OkHttpClient.Builder().addInterceptor {
            calls.incrementAndGet(); response(it.request(), "", 302).header("Location", "https://unrelated.example.invalid/").build()
        }.build()
        OperatorPanelRelay("http://station.example.invalid", client).use { relay ->
            OkHttpClient().newCall(Request.Builder().url(relay.origin + "/operator/").build()).execute().use {
                assertEquals(302, it.code); assertNull(it.header("Location"))
            }
            assertEquals(1, calls.get())
        }
    }
    @Test fun actualTunnelPrefixIsRepairedForBrowserAndClosingDisablesListener() {
        ServerSocket(0).use { upstream ->
            val serve = thread {
                upstream.accept().use { socket ->
                    val input = socket.getInputStream().bufferedReader()
                    while (!input.readLine().isNullOrEmpty()) { }
                    socket.getOutputStream().write("prefixHTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\npanel".toByteArray())
                }
            }
            val relay = OperatorPanelRelay("http://127.0.0.1:${upstream.localPort}",
                OkHttpClient.Builder().socketFactory(RustDeskSocketFactory()).build())
            val port = java.net.URI(relay.origin).port
            OkHttpClient().newCall(Request.Builder().url(relay.origin + "/operator/").build()).execute().use { assertEquals("panel", it.body.string()) }
            relay.close(); serve.join(2000)
            assertThrows(java.net.ConnectException::class.java) { Socket("127.0.0.1", port).close() }
        }
    }
}
