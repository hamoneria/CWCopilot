package app.cwcopilot.mobile.core.network

import kotlinx.serialization.json.Json

object AgentJson {
    val format: Json = Json {
        ignoreUnknownKeys = true
        isLenient = false
        explicitNulls = true
        encodeDefaults = true
    }
}
