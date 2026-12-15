package app.cwcopilot.mobile.core.data

import java.net.URI

object AgentOriginValidator {
    fun normalize(value: String, trustedHttp: Boolean): String {
        val candidate = value.trim()
        require(candidate.isNotEmpty()) { "Origin is required." }
        val uri = runCatching { URI(candidate) }
            .getOrElse { throw IllegalArgumentException("Origin is not a valid URI.") }
        val scheme = uri.scheme?.lowercase()
        require(scheme == "https" || scheme == "http") {
            "Only HTTPS or trusted HTTP origins are supported."
        }
        require(uri.isAbsolute && !uri.host.isNullOrBlank()) {
            "Origin must contain a host."
        }
        require(uri.rawUserInfo == null) { "Origin must not contain user information." }
        require(uri.rawQuery == null) { "Origin must not contain a query." }
        require(uri.rawFragment == null) { "Origin must not contain a fragment." }
        require(uri.rawPath.isNullOrEmpty() || uri.rawPath == "/") {
            "Origin must not contain a path."
        }
        require(scheme != "http" || trustedHttp) {
            "HTTP requires explicit trusted LAN/VPN confirmation."
        }
        require(uri.port in -1..65_535) { "Origin port is invalid." }

        val port = if (uri.port == -1) "" else ":${uri.port}"
        return "$scheme://${formatHost(uri.host)}$port"
    }

    private fun formatHost(host: String): String =
        if (':' in host && !host.startsWith("[")) "[$host]" else host.lowercase()
}
