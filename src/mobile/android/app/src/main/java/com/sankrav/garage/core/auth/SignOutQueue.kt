package com.sankrav.garage.core.auth

import android.content.Context
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.sankrav.garage.GarageApplication
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.SignOutRequest
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.api.jsonOf
import com.sankrav.garage.core.storage.SecretStore
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.Serializable

@Serializable
internal class SignOutReceipt(
    val centralSignOut: String,
)

/** Persist only the revocation capability, never a bearer or refresh token. WorkManager knows no secrets. */
internal class SignOutQueue(
    private val api: GarageApi,
    private val store: SecretStore,
    private val schedule: () -> Unit,
) {
    private val storage = Mutex()
    private val sending = Mutex()
    val pending = MutableStateFlow(false)

    suspend fun recover() {
        val retry =
            storage.withLock {
                val queued = read().isNotEmpty()
                pending.value = queued || store.read(FRESH) != null
                queued
            }
        if (retry) schedule()
    }

    suspend fun enqueue(token: String) =
        storage.withLock {
            store.write(FRESH, "true")
            write(read() + token)
            pending.value = true
        }

    /** Even a successfully submitted revocation is asynchronous at Account. The next login must get a new SID. */
    suspend fun beforeLogin(): Boolean {
        val queued = storage.withLock { read().isNotEmpty() }
        if (queued && withTimeoutOrNull(FLUSH_LIMIT_MS) { drain() } != true) schedule()
        return queued || pending.value || storage.withLock { store.read(FRESH) != null }
    }

    suspend fun loggedIn() =
        storage.withLock {
            try {
                if (read().isEmpty()) store.write(FRESH, "")
            } catch (_: StorageFailure) {
                // Keeping the marker forces a conservative fresh authentication on the next start.
            }
            pending.value = false
        }

    suspend fun send() {
        if (!drain()) schedule()
    }

    suspend fun drain(): Boolean =
        sending.withLock {
            val tokens = storage.withLock { read() }
            for (token in tokens) {
                val accepted =
                    try {
                        val request = jsonOf(SignOutRequest(signOutToken = token))
                        api.send<SignOutReceipt>(Verb.Post, "auth/sign-out", null, request).value.centralSignOut == "pending"
                    } catch (failure: ApiFailure) {
                        failure.status in REJECTED
                    } catch (_: GarageFailure) {
                        false
                    }
                if (!accepted) return false
                storage.withLock { write(read() - token) }
            }
            true
        }

    private suspend fun read(): Set<String> = store.read(KEY)?.let { api.decode<Set<String>>(it) }.orEmpty()

    private suspend fun write(tokens: Set<String>) = store.write(KEY, if (tokens.isEmpty()) "" else garageJson.encodeToString(tokens))

    companion object {
        private val REJECTED = setOf(400, 401, 403, 410)
        private const val FLUSH_LIMIT_MS = 3_000L
        private const val FRESH = "garage-logout-fresh"
        private const val KEY = "garage-revocations"
    }
}

internal class SignOutWorker(
    context: Context,
    params: WorkerParameters,
) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        val session = (applicationContext as GarageApplication).services.session
        return try {
            if (session.signOuts.drain()) Result.success() else Result.retry()
        } catch (_: GarageFailure) {
            Result.retry()
        }
    }

    companion object {
        fun enqueue(context: Context) {
            val constraints = Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build()
            val request = OneTimeWorkRequestBuilder<SignOutWorker>().setConstraints(constraints).build()
            WorkManager.getInstance(context).enqueueUniqueWork("garage-sign-out", ExistingWorkPolicy.APPEND_OR_REPLACE, request)
        }
    }
}
