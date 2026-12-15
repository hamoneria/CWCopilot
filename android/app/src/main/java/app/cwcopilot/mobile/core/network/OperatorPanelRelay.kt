package app.cwcopilot.mobile.core.network

import okhttp3.OkHttpClient
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.BufferedInputStream
import java.io.Closeable
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.Collections
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.SynchronousQueue
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit

// Мост нужен только для браузера: секреты вводит сама панель, привилегии клиента не переносятся.
class OperatorPanelRelay(origin: String, client: OkHttpClient) : Closeable {
    private val client = client.newBuilder().followRedirects(false).followSslRedirects(false)
        .retryOnConnectionFailure(false).connectTimeout(10, TimeUnit.SECONDS).readTimeout(35, TimeUnit.SECONDS).build()
    private val upstream = origin.toHttpUrl().also { require(it.scheme == "http" && it.encodedPath == "/") }
    private val listener = ServerSocket(0, 8, InetAddress.getByName("127.0.0.1"))
    val origin = "http://127.0.0.1:${listener.localPort}"
    private val authority = "127.0.0.1:${listener.localPort}"
    private val sockets = Collections.newSetFromMap(ConcurrentHashMap<Socket, Boolean>())
    private val workers = ThreadPoolExecutor(0, 8, 30, TimeUnit.SECONDS, SynchronousQueue(),
        { work -> Thread(work, "cw-panel-request").apply { isDaemon = true } })
    private val acceptor = Thread({
        while (!listener.isClosed) {
            val socket = try { listener.accept() } catch (_: Exception) { break }
            sockets.add(socket)
            try {
                workers.execute {
                    try { socket.use { if (!listener.isClosed) handle(it) } }
                    finally { sockets.remove(socket) }
                }
            } catch (_: java.util.concurrent.RejectedExecutionException) {
                sockets.remove(socket)
                runCatching { socket.close() }
            }
        }
    }, "cw-panel-relay").apply { isDaemon = true; start() }

    private fun handle(socket: Socket) {
        try {
            socket.soTimeout = 15_000
            val input = BufferedInputStream(socket.getInputStream())
            val first = line(input, 4096).split(' ')
            if (first.size != 3 || first[2] != "HTTP/1.1") return reject(socket, 400)
            val method = first[0]; val target = first[1]
            if (method !in setOf("GET", "POST", "PUT", "DELETE") ||
                (!target.startsWith("/api/v1/") && !target.startsWith("/operator/")) ||
                target.contains('\\') || target.contains('#')) return reject(socket, 403)
            val headers = mutableMapOf<String, String>()
            var size = 0
            while (true) {
                val value = line(input, 8192); size += value.length
                if (size > 32_768) return reject(socket, 431)
                if (value.isEmpty()) break
                val colon = value.indexOf(':')
                if (colon < 1) return reject(socket, 400)
                val name = value.substring(0, colon).lowercase()
                if (headers.put(name, value.substring(colon + 1).trim()) != null) return reject(socket, 400)
            }
            if (headers["host"] != authority || headers["sec-fetch-site"] == "cross-site" ||
                (headers["origin"] != null && headers["origin"] != origin) ||
                (target.startsWith("/api/") && headers["x-cwcopilot-browser"] != "1")) return reject(socket, 403)
            if (headers.containsKey("transfer-encoding")) return reject(socket, 400)
            val length = headers["content-length"]?.toIntOrNull() ?: if (headers.containsKey("content-length")) -1 else 0
            if (length !in 0..65_536) return reject(socket, 413)
            val body = ByteArray(length)
            var read = 0
            while (read < length) { val count = input.read(body, read, length - read); if (count < 0) return; read += count }
            val path = target.substringBefore('?')
            val url = upstream.newBuilder().encodedPath(path).encodedQuery(target.substringAfter('?', "").ifEmpty { null }).build()
            // После нормализации пути нельзя выйти за пределы штатной панели/API.
            if (!url.encodedPath.startsWith("/api/v1/") && !url.encodedPath.startsWith("/operator/")) return reject(socket, 403)
            val request = Request.Builder().url(url).method(method,
                if (method == "POST" || method == "PUT" || length > 0) body.toRequestBody() else null)
            headers.forEach { (name, value) ->
                if (name.startsWith("x-cwcopilot-") || name in setOf("content-type", "accept", "sec-fetch-site", "sec-fetch-mode", "sec-fetch-dest")) request.header(name, value)
            }
            if (headers["origin"] != null) request.header("Origin", upstream.toString().trimEnd('/'))
            // CW может длиться до45с; остальные команды, включая STOP, не ждут этот запрос.
            val upstreamClient = if (method == "POST" && url.encodedPath == "/api/v1/radio/cw/send")
                client.newBuilder().readTimeout(60, TimeUnit.SECONDS).build() else client
            upstreamClient.newCall(request.build()).execute().use { response ->
                val output = socket.getOutputStream()
                val responseHead = buildString {
                    append("HTTP/1.1 ${response.code} Response\r\nConnection: close\r\nCache-Control: no-store\r\n")
                    for (name in listOf("Content-Type", "Content-Security-Policy", "X-Content-Type-Options", "Referrer-Policy"))
                        response.header(name)?.let { append("$name: $it\r\n") }
                    append("\r\n")
                }
                output.write(responseHead.toByteArray(Charsets.US_ASCII)); output.flush()
                val buffer = ByteArray(8192)
                response.body?.byteStream()?.let { stream ->
                    while (!socket.isClosed) { val count = stream.read(buffer); if (count < 0) break; output.write(buffer, 0, count); output.flush() }
                }
            }
        } catch (_: Exception) { /* Закрытие вкладки/профиля отменяет запрос; TX никогда не повторяется. */ }
    }

    private fun line(input: BufferedInputStream, limit: Int): String {
        val result = StringBuilder()
        while (result.length <= limit) {
            val value = input.read(); check(value >= 0)
            if (value == 10) return result.toString().removeSuffix("\r")
            check(value == 13 || value in 32..126); result.append(value.toChar())
        }
        error("Request header too large")
    }
    private fun reject(socket: Socket, code: Int) { socket.getOutputStream().write("HTTP/1.1 $code Denied\r\nConnection: close\r\nContent-Length: 0\r\n\r\n".toByteArray()) }
    override fun close() {
        listener.close()
        workers.shutdownNow()
        // После shutdownNow новые сокеты не попадут в обработчик и закроются в acceptor.
        sockets.forEach { runCatching { it.close() } }
        client.dispatcher.cancelAll(); client.connectionPool.evictAll()
    }
}
