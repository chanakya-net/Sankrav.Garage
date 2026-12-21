package com.sankrav.garage.core.auth

import android.content.Context
import com.sankrav.garage.core.db.GarageDatabase
import com.sankrav.garage.core.storage.SecretStore
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File

/** Runs after upload and push participants detach. Personal phones keep their account-scoped unresolved work. */
internal class SharedPhoneCleanup(
    private val context: Context,
    private val store: SecretStore,
    private val database: GarageDatabase,
) : SessionParticipant {
    override suspend fun clearAccount(userId: String) {
        store.write(AuthRepository.PENDING, "")
        clearSharedWork()
    }

    suspend fun clearSharedWork() {
        if (store.read(AuthRepository.SHARED) != "true") return
        withContext(Dispatchers.IO) {
            database.clearAllTables()
            val files = File(context.filesDir, "outbox")
            if (files.exists() && !files.deleteRecursively()) throw StorageFailure()
            val slots = context.noBackupFilesDir.listFiles() ?: throw StorageFailure()
            for (slot in slots.filter { it.name.startsWith("workshop-create-") }) {
                if (!slot.delete() && slot.exists()) throw StorageFailure()
            }
        }
    }
}
