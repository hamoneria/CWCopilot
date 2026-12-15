package app.cwcopilot.mobile.core.data

import android.content.Context
import androidx.core.content.edit
import java.security.MessageDigest

object StationPassword {
    fun encode(password: String): String = MessageDigest.getInstance("SHA-256")
        .digest(("CWCopilot/password/v1/" + password).toByteArray(Charsets.UTF_8))
        .joinToString("") { "%02X".format(it) }
}

interface SessionDraftStore {
    fun read(nodeId: String): String?
    fun write(nodeId: String, text: String?)
}
class MemorySessionDraftStore : SessionDraftStore {
    private val values = mutableMapOf<String, String>()
    override fun read(nodeId: String) = values[nodeId]
    override fun write(nodeId: String, text: String?) { if (text == null) values.remove(nodeId) else values[nodeId] = text }
}
class AndroidSessionDraftStore(context: Context) : SessionDraftStore {
    private val preferences = context.getSharedPreferences("unsaved_cw_drafts", Context.MODE_PRIVATE)
    override fun read(nodeId: String): String? = preferences.getString(nodeId, null)
    override fun write(nodeId: String, text: String?) {
        preferences.edit {
            if (text == null) remove(nodeId)
            else putString(nodeId, text.take(if (nodeId.startsWith("context:")) 512 else 120))
        }
    }
}
