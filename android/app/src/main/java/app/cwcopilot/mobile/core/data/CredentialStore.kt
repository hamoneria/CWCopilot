package app.cwcopilot.mobile.core.data

interface CredentialStore {
    suspend fun put(id: String, value: String)

    suspend fun get(id: String): String?

    suspend fun delete(id: String)
}
