package com.sankrav.garage.core.notifications

import com.google.firebase.messaging.FirebaseMessagingService
import com.google.firebase.messaging.RemoteMessage
import com.sankrav.garage.core.auth.StaleScope
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeoutOrNull

/** Where the services live, without this core class depending on the application type. */
internal interface PushHost {
    val push: PushRegistration

    suspend fun startServices()
}

/**
 * Receives data-only pushes. The payload carries a type, a binding id and an alert id, nothing else; it is never
 * logged. Delivery re-reads alerts with the current session before anything is shown.
 */
internal class GarageMessagingService : FirebaseMessagingService() {
    private val host get() = application as PushHost

    override fun onRegistered(token: String) {
        // This callback can be what started the process. Keep FCM's thread (and so the process) until the remembered
        // session is restored and the token is registered. Restoring can need a token refresh before the POST, so this
        // gets a longer budget than a data push, still inside FCM's roughly 20 s service window. If it runs out, the
        // next foreground start registers the token anyway.
        runBlocking {
            withTimeoutOrNull(REGISTER_BUDGET_MS) {
                host.startServices()
                host.push.tokenChanged(token)?.join()
            }
        }
    }

    override fun onUnregistered(token: String) {
        host.push.tokenRemoved(token)
    }

    /** Some pushes never arrived (too many pending, or the device was offline too long): read alerts again. */
    override fun onDeletedMessages() {
        host.push.messagesDropped()
    }

    override fun onMessageReceived(message: RemoteMessage) {
        val data = message.data
        if (data["type"] != TYPE || data.size != FIELDS) return
        val binding = data["bindingId"] ?: return
        val alert = data["alertId"] ?: return
        if (!PushRegistration.ID.matches(binding) || !PushRegistration.ID.matches(alert)) return
        // FCM gives a data message a short window on this background thread; stay well inside it.
        runBlocking {
            try {
                withTimeoutOrNull(BUDGET_MS) {
                    host.startServices()
                    host.push.deliver(AlertTap(binding, alert))
                }
            } catch (_: StaleScope) {
                // The workspace changed while the alert was read; the push is dropped, never shown to the next person.
            }
        }
    }

    private companion object {
        const val TYPE = "staff_alert"
        const val FIELDS = 3
        const val BUDGET_MS = 8_000L
        const val REGISTER_BUDGET_MS = 18_000L
    }
}
