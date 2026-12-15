package app.cwcopilot.mobile.core.data

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

class AndroidKeystoreCredentialStore(
    context: Context,
) : CredentialStore {
    private val credentialDirectory = File(context.noBackupFilesDir, "credentials")

    override suspend fun put(id: String, value: String) = withContext(Dispatchers.IO) {
        requireValidId(id)
        require(value.isNotBlank()) { "Credential must not be blank." }
        credentialDirectory.mkdirs()
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, getOrCreateKey())
        val encrypted = cipher.doFinal(value.encodeToByteArray())
        val destination = fileFor(id)
        val temporary = File(credentialDirectory, "$id.tmp")
        DataOutputStream(temporary.outputStream().buffered()).use { output ->
            output.writeInt(FORMAT_VERSION)
            output.writeInt(cipher.iv.size)
            output.write(cipher.iv)
            output.writeInt(encrypted.size)
            output.write(encrypted)
        }
        check(temporary.renameTo(destination) || copyReplacing(temporary, destination)) {
            "Credential could not be stored."
        }
    }

    override suspend fun get(id: String): String? = withContext(Dispatchers.IO) {
        requireValidId(id)
        val source = fileFor(id)
        if (!source.isFile) {
            return@withContext null
        }
        DataInputStream(source.inputStream().buffered()).use { input ->
            require(input.readInt() == FORMAT_VERSION) { "Unsupported credential format." }
            val ivSize = input.readInt()
            require(ivSize in 12..32) { "Invalid credential IV." }
            val iv = ByteArray(ivSize).also(input::readFully)
            val encryptedSize = input.readInt()
            require(encryptedSize in 1..MAX_CIPHERTEXT_BYTES) {
                "Invalid credential payload."
            }
            val encrypted = ByteArray(encryptedSize).also(input::readFully)
            val cipher = Cipher.getInstance(TRANSFORMATION)
            cipher.init(Cipher.DECRYPT_MODE, getOrCreateKey(), GCMParameterSpec(128, iv))
            cipher.doFinal(encrypted).decodeToString()
        }
    }

    override suspend fun delete(id: String) = withContext(Dispatchers.IO) {
        requireValidId(id)
        val file = fileFor(id)
        if (file.exists() && !file.delete()) {
            throw IllegalStateException("Credential could not be deleted.")
        }
    }

    private fun getOrCreateKey(): SecretKey {
        val keyStore = KeyStore.getInstance(KEYSTORE_PROVIDER).apply { load(null) }
        (keyStore.getKey(KEY_ALIAS, null) as? SecretKey)?.let { return it }
        val generator = KeyGenerator.getInstance(
            KeyProperties.KEY_ALGORITHM_AES,
            KEYSTORE_PROVIDER,
        )
        generator.init(
            KeyGenParameterSpec.Builder(
                KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
            )
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .setRandomizedEncryptionRequired(true)
                .build(),
        )
        return generator.generateKey()
    }

    private fun fileFor(id: String): File = File(credentialDirectory, "$id.credential")

    private fun requireValidId(id: String) {
        require(ID_PATTERN.matches(id)) { "Invalid credential identifier." }
    }

    private fun copyReplacing(source: File, destination: File): Boolean =
        runCatching {
            source.copyTo(destination, overwrite = true)
            check(source.delete())
            true
        }.getOrDefault(false)

    private companion object {
        const val KEYSTORE_PROVIDER = "AndroidKeyStore"
        const val KEY_ALIAS = "cwcopilot.agent.credentials.v1"
        const val TRANSFORMATION = "AES/GCM/NoPadding"
        const val FORMAT_VERSION = 1
        const val MAX_CIPHERTEXT_BYTES = 16 * 1024
        val ID_PATTERN = Regex("[a-f0-9-]{36}")
    }
}
