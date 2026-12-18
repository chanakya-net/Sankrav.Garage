package com.sankrav.garage.core.notifications

import android.content.Context
import com.google.firebase.FirebaseApp
import com.google.firebase.FirebaseOptions
import com.google.firebase.messaging.FirebaseMessaging
import com.sankrav.garage.BuildConfig
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withTimeoutOrNull
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

/** Where FCM tokens come from. Unconfigured builds use [NoPushTokens] and rely on foreground polling. */
internal interface PushTokens {
    val configured: Boolean

    /** The current registration token. Throws [PushUnavailable] when the device cannot provide one. */
    suspend fun token(): String

    /** Forgets the cached token at once, without I/O, so nothing registers it again. */
    fun forget() = Unit

    /** Unregisters the token on this device, so a later sign-in gets a new one. May wait on the network. */
    suspend fun delete()

    /** FCM reported a new registration token. */
    fun changed(token: String) = Unit

    /** FCM reported that [token] was unregistered. A newer token already reported is kept. */
    fun removed(token: String) = Unit
}

internal class PushUnavailable(
    cause: Throwable? = null,
) : Exception("Push unavailable", cause)

internal object NoPushTokens : PushTokens {
    override val configured = false

    override suspend fun token(): String = throw PushUnavailable()

    override suspend fun delete() = Unit
}

/**
 * Firebase is started by hand from build-time options: the manifest removes Firebase's start-up provider and turns
 * off messaging auto-init, so nothing contacts Google until a signed-in person has allowed notifications.
 */
internal class FirebasePushTokens(
    private val context: Context,
) : PushTokens {
    override val configured = true
    private val latest = MutableStateFlow<String?>(null)

    private val messaging: FirebaseMessaging by lazy {
        if (FirebaseApp.getApps(context).isEmpty()) {
            val options =
                FirebaseOptions
                    .Builder()
                    .setApplicationId(BuildConfig.FIREBASE_APPID)
                    .setApiKey(BuildConfig.FIREBASE_APIKEY)
                    .setProjectId(BuildConfig.FIREBASE_PROJECTID)
                    .setGcmSenderId(BuildConfig.FIREBASE_SENDERID)
                    .build()
            FirebaseApp.initializeApp(context, options)
        }
        FirebaseMessaging.getInstance()
    }

    /** Registration reports its token through [GarageMessagingService.onRegistered], cached or new. */
    override suspend fun token(): String {
        latest.value?.let { return it }
        try {
            awaitTask<Void?> { listener -> messaging.register().addOnCompleteListener(listener) }
        } catch (error: IllegalStateException) {
            throw PushUnavailable(error)
        }
        return withTimeoutOrNull(TOKEN_WAIT_MS) { latest.filterNotNull().first() } ?: throw PushUnavailable()
    }

    override fun forget() {
        latest.value = null
    }

    override suspend fun delete() {
        forget()
        // Someone who never allowed notifications never started Firebase; signing out must not start it either.
        if (FirebaseApp.getApps(context).isEmpty()) return
        try {
            awaitTask<Void?> { listener -> messaging.unregister().addOnCompleteListener(listener) }
        } catch (_: PushUnavailable) {
            // Nothing to delete, or no network: the server binding is already gone.
        }
    }

    override fun changed(token: String) {
        latest.value = token.takeIf { it.isNotBlank() }
    }

    override fun removed(token: String) {
        latest.compareAndSet(token, null)
    }

    private suspend fun <T> awaitTask(start: (com.google.android.gms.tasks.OnCompleteListener<T>) -> Unit): T =
        suspendCancellableCoroutine { continuation ->
            start { task ->
                if (task.isSuccessful) {
                    continuation.resume(task.result)
                } else {
                    continuation.resumeWithException(PushUnavailable(task.exception))
                }
            }
        }

    companion object {
        private const val TOKEN_WAIT_MS = 20_000L

        fun create(context: Context): PushTokens = if (BuildConfig.PUSH_CONFIGURED) FirebasePushTokens(context) else NoPushTokens
    }
}
