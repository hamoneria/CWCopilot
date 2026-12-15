package app.cwcopilot.mobile.core.network

import app.cwcopilot.mobile.core.data.ConnectionNode
import java.io.ByteArrayInputStream
import java.io.IOException
import java.net.ServerSocket
import kotlinx.coroutines.async
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test

class RustDeskTransportTest {
    @Test fun prefixRemovedOnceAndBodyContainingHttpRemainsUnmodified() {
        val http = "HTTP/1.1 200 OK\r\nContent-Length: 13\r\n\r\nHTTP/1.1 BODY"
        for (prefix in listOf("", "synthetic-prefix", "HTTHH")) {
            assertEquals(http, RustDeskResponseStream(ByteArrayInputStream((prefix + http).toByteArray())).bufferedReader().readText())
        }
    }
    @Test fun invalidPrefixIsBoundedAndNeverTreatedAsAResponse() {
        assertThrows(IOException::class.java) { RustDeskResponseStream(ByteArrayInputStream(ByteArray(8193) { 65 })).read() }
        assertThrows(IOException::class.java) { RustDeskResponseStream(ByteArrayInputStream("truncated".toByteArray())).read() }
    }
    @Test fun explicitCompatibilityIsAppliedToActualHttpConnection() = runBlocking {
        ServerSocket(0).use { server ->
            server.soTimeout = 5000
            val response = """{"protocolVersion":"1.0","serviceVersion":"synthetic","status":"Healthy","startedAtUtc":"2026-01-01T00:00:00Z","timestampUtc":"2026-01-01T00:00:00Z","accessRole":"Robot"}"""
            val request = async(Dispatchers.IO) {
                server.accept().use { socket ->
                    socket.soTimeout = 5000
                    val reader = socket.getInputStream().bufferedReader()
                    while (!reader.readLine().isNullOrEmpty()) { }
                    socket.getOutputStream().write(("synthetic-tunnel-prefixHTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: ${response.toByteArray().size}\r\nConnection: close\r\n\r\n" + response).toByteArray())
                }
            }
            val node = ConnectionNode("synthetic", "Training", "http://127.0.0.1:${server.localPort}", true, rustDeskCompatibility = true)
            val client = AgentTransportFactory().create(node, null, "synthetic-client")
            assertEquals("Robot", client.getHealth().accessRole)
            request.await()
        }
    }
    @Test fun compatibilityDoesNotSilentlyBypassTls() {
        val node = ConnectionNode("synthetic", "Training", "https://station.example.invalid", false, rustDeskCompatibility = true)
        assertThrows(IllegalArgumentException::class.java) { AgentTransportFactory().create(node, null, "synthetic-client") }
    }
}
