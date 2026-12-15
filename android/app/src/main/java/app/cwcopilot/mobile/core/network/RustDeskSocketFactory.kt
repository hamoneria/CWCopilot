package app.cwcopilot.mobile.core.network

import java.io.IOException
import java.io.InputStream
import java.io.PushbackInputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import javax.net.SocketFactory

// Некоторые TCP-туннели добавляют служебный префикс перед первым HTTP-ответом.
// Только явно выбранная совместимость HTTP; TLS и повторная отправка не меняются.
class RustDeskSocketFactory : SocketFactory() {
    override fun createSocket(): Socket = object : Socket() {
        private var responseStream: InputStream? = null
        @Synchronized override fun getInputStream(): InputStream = responseStream
            ?: RustDeskResponseStream(super.getInputStream()).also { responseStream = it }
    }
    override fun createSocket(host: String, port: Int): Socket = connected(InetSocketAddress(host, port))
    override fun createSocket(host: InetAddress, port: Int): Socket = connected(InetSocketAddress(host, port))
    override fun createSocket(host: String, port: Int, local: InetAddress, localPort: Int): Socket =
        connected(InetSocketAddress(host, port), InetSocketAddress(local, localPort))
    override fun createSocket(host: InetAddress, port: Int, local: InetAddress, localPort: Int): Socket =
        connected(InetSocketAddress(host, port), InetSocketAddress(local, localPort))
    private fun connected(remote: InetSocketAddress, local: InetSocketAddress? = null): Socket = createSocket().apply {
        try { if (local != null) bind(local); connect(remote) } catch (failure: Exception) { close(); throw failure }
    }
}

internal class RustDeskResponseStream(source: InputStream) : InputStream() {
    private val input = PushbackInputStream(source, Marker.size)
    private var ready = false
    private fun prepare() {
        if (ready) return
        var matched = 0
        repeat(8192) {
            val value = input.read()
            if (value < 0) throw IOException("Tunnel closed before HTTP response")
            matched = if (value == Marker[matched].toInt()) matched + 1 else if (value == Marker[0].toInt()) 1 else 0
            if (matched == Marker.size) { input.unread(Marker); ready = true; return }
        }
        throw IOException("Tunnel response exceeds prefix limit")
    }
    override fun read(): Int { prepare(); return input.read() }
    override fun read(bytes: ByteArray, offset: Int, length: Int): Int {
        if (length == 0) return 0
        prepare(); return input.read(bytes, offset, length)
    }
    override fun available(): Int = if (ready) input.available() else 0
    override fun close() = input.close()
    companion object { private val Marker = "HTTP/1.".toByteArray(Charsets.US_ASCII) }
}
