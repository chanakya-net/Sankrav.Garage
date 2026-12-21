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
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.serialization.Serializable

@Serializable
private class SignOutReceipt(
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
        if (storage.withLock { read().isNotEmpty() }) {
            pending.value = true
            schedule()
        }
    }

    suspend fun enqueue(token: String) =
        storage.withLock {
            write(read() + token)
            pending.value = true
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
