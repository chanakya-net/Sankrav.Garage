package com.sankrav.garage.core.storage

import android.content.Context
import android.util.AtomicFile
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException

internal class AndroidSecretStore(
    private val app: Context,
) : SecretStore {
    private val mutex = Mutex()
    private val aead = KeystoreAead(KEY_NAME)

    override suspend fun read(name: String): String? =
        access(name) { file ->
            if (file.baseFile.exists()) aead.open(file.readFully(), name.toByteArray()).decodeToString() else null
        }

    override suspend fun write(
        name: String,
        value: String,
    ) {
        access(name) { file ->
            // Removing a credential must also work when encryption or allocation fails.
            if (value.isEmpty()) {
                file.delete()
                if (file.baseFile.exists()) throw StorageFailure()
                return@access
            }
            val bytes = aead.seal(value.toByteArray(), name.toByteArray())
            val output = file.startWrite()
            try {
                output.write(bytes)
                output.fd.sync()
                file.finishWrite(output)
            } catch (error: IOException) {
                file.failWrite(output)
                throw error
            }
            // AtomicFile may only log a failed rename. Prove persistence before sending a one-use command.
            if (!file.readFully().contentEquals(bytes)) throw StorageFailure()
        }
    }

    private suspend fun <T> access(
        name: String,
        action: (AtomicFile) -> T,
    ): T =
        withContext(Dispatchers.IO) {
            require(name.matches(Regex("[a-zA-Z0-9-]+"))) { "Invalid storage key" }
            mutex.withLock {
                try {
                    action(AtomicFile(File(app.noBackupFilesDir, name)))
                } catch (_: IOException) {
                    throw StorageFailure()
                }
            }
        }

    private companion object {
        const val KEY_NAME = "garage-secrets-v1"
    }
}
