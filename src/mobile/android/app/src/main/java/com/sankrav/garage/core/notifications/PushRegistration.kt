package com.sankrav.garage.core.notifications

import android.content.Context
import android.content.SharedPreferences
import androidx.core.content.edit
import com.sankrav.garage.core.alerts.AlertRepository
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.jsonOf
import com.sankrav.garage.core.auth.Credentials
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionParticipant
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.StaleScope
import com.sankrav.garage.core.auth.Workspace
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.distinctUntilChangedBy
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.Serializable
import java.security.MessageDigest
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean

@Serializable
internal class PushTokenRequest(
    val token: String,
    val platform: String,
    val installationId: String,
    val workshopId: String,
    val bindingId: String,
) {
    override fun toString() = "PushTokenRequest(redacted)"
}

@Serializable
internal class PushTokenRemoval(
    val installationId: String,
    val bindingId: String,
)

/** The binding the server knows for this installation. Only its random id travels in a push. */
internal data class PushBinding(
    val bindingId: String,
    val owner: String,
)

/** What the server last accepted in this process: which token, for which workspace epoch and binding. */
private data class SentToken(
    val token: String,
    val epoch: Long,
    val bindingId: String,
)

/**
 * One FCM binding per person, membership, role and workshop (SPEC 4.7). The binding id survives process restarts, so a
 * push that wakes the app can still be matched; leaving a workspace (switch, role change, expiry or sign-out) forgets
 * it, so the next activation always registers a fresh id and a push meant for an earlier workspace never matches.
 * Sign-out clears the stored binding and every alert notification at once; unregistering the FCM token and deleting
 * the binding on the server (with the outgoing bearer) run afterwards in the background. A workspace change in the
 * middle of a call ends that call quietly.
 */
internal class PushRegistration(
    private val prefs: SharedPreferences,
    private val api: GarageApi,
    private val session: SessionCoordinator,
    private val tokens: PushTokens,
    private val notifier: AlertSink,
    private val scope: CoroutineScope,
) : SessionParticipant {
    private val mutex = Mutex()
    private val alerts = AlertRepository(api, session)
    private val mutableReady = MutableStateFlow(false)
    private val mutableAllowed = MutableStateFlow(true)
    private val mutableHints = MutableSharedFlow<Unit>(extraBufferCapacity = 8)
    private val started = AtomicBoolean(false)

    /** What the server last accepted, in memory only, so a repeated callback for the same token sends nothing. */
    @Volatile
    private var sent: SentToken? = null

    /**
     * Bindings forgotten when their workspace ended, each with the account it belonged to, kept in memory until a
     * revocation for that account asks the server to delete them.
     */
    private val outgoing = ConcurrentHashMap<String, String>()

    /** Guards [ended] and the commit of a registration, so a workspace that ended can never be written back. */
    private val lock = Any()

    /** Advances whenever a workspace ends; a registration that started before commits nothing. */
    private var ended = 0L

    /** The FCM unregistration started at sign-out. Registration waits for it, so it never sends that token again. */
    @Volatile
    private var unregistering: Job? = null

    /** True while a binding for the active workspace is registered and notifications may be shown. */
    val ready: StateFlow<Boolean> = mutableReady.asStateFlow()

    /** Whether this app may post notifications, as last checked (start, foreground, registration). */
    val allowed: StateFlow<Boolean> = mutableAllowed.asStateFlow()

    /** Requests for a foreground alert refresh: a validated push, or pushes FCM dropped before delivery. */
    val hints: SharedFlow<Unit> = mutableHints.asSharedFlow()

    val configured get() = tokens.configured

    fun start() {
        if (!started.compareAndSet(false, true)) return
        mutableAllowed.value = notifier.enabled()
        scope.launch {
            session.state.distinctUntilChangedBy { (it as? SessionState.Active)?.workspace?.epoch }.collect { state ->
                val workspace = (state as? SessionState.Active)?.workspace
                if (workspace == null) mutableReady.value = false else register(workspace)
            }
        }
        scope.launch {
            // A remembered session that could not be restored (expired, revoked) ends without a workspace to leave, so
            // neither leaveWorkspace nor clearAccount runs: its binding and notifications must still go.
            session.state.collect { if (it is SessionState.SignedOut) endWorkspace(null) }
        }
    }

    /**
     * The app came to the foreground. Notification access may have changed in system settings meanwhile: losing it
     * stops relying on push (so alerts poll), and gaining it registers the active workspace.
     */
    fun foreground() {
        val enabled = notifier.enabled()
        mutableAllowed.value = enabled
        if (!tokens.configured) return
        if (!enabled) {
            mutableReady.value = false
        } else if (!ready.value) {
            refresh()
        }
    }

    /** FCM reported a token, cached or new. A token the server has not accepted is sent for the active workspace. */
    fun tokenChanged(token: String): Job? {
        tokens.changed(token)
        return if (token != sent?.token) refresh() else null
    }

    /** FCM unregistered [token]. When it was the registered one, push is unusable until a new token is registered. */
    fun tokenRemoved(token: String) {
        tokens.removed(token)
        if (sent?.token != token) return
        sent = null
        mutableReady.value = false
        refresh()
    }

    /** FCM dropped pushes for this device (too many pending, or too long offline): alerts must be read again. */
    fun messagesDropped() {
        mutableHints.tryEmit(Unit)
    }

    /**
     * After a permission grant, a token change or a foreground: register the active workspace again. A remembered
     * session that is still being restored (a push or token callback can start the process) is waited for.
     */
    fun refresh(): Job =
        scope.launch {
            val settled = session.state.first { it != SessionState.Restoring }
            (settled as? SessionState.Active)?.workspace?.let { register(it) }
        }

    private fun active(workspace: Workspace) = (session.state.value as? SessionState.Active)?.workspace?.epoch == workspace.epoch

    private suspend fun register(workspace: Workspace) =
        mutex.withLock {
            // A token being unregistered at sign-out must be gone before the next registration asks for one.
            unregistering?.join()
            val generation = synchronized(lock) { ended }
            // A queued request for a workspace that already ended must not touch the state of the one after it.
            if (!active(workspace)) return@withLock
            mutableAllowed.value = notifier.enabled()
            if (!tokens.configured || !mutableAllowed.value) {
                mutableReady.value = false
                return@withLock
            }
            val owner = ownerOf(workspace)
            val next = stored()?.takeIf { it.owner == owner } ?: PushBinding(UUID.randomUUID().toString(), owner)
            try {
                val token = tokens.token()
                val accepted = SentToken(token, workspace.epoch, next.bindingId)
                // Registration reports its own token back through tokenChanged: that echo must not send it twice.
                if (ready.value && sent == accepted) return@withLock
                val body = PushTokenRequest(token, PLATFORM, installationId(), workspace.workshop.workshopId, next.bindingId)
                session.write(workspace.epoch) { bearer -> api.sendNoContent(Verb.Post, PATH, bearer, jsonOf(body)) }
                commit(workspace, generation, next, accepted)
            } catch (_: GarageFailure) {
                mutableReady.value = false
            } catch (_: PushUnavailable) {
                mutableReady.value = false
            } catch (_: StaleScope) {
                // The workspace changed mid-call. The collector registers the new one next; it must not end here.
                mutableReady.value = false
            }
        }

    /**
     * Records an accepted registration, unless its workspace ended while the request was in flight: leaving and
     * sign-out do not wait for the network, so they advance [ended] instead and this commit sees it under [lock].
     */
    private fun commit(
        workspace: Workspace,
        generation: Long,
        binding: PushBinding,
        accepted: SentToken,
    ) = synchronized(lock) {
        if (ended != generation || !active(workspace)) return@synchronized
        prefs.edit {
            putString(KEY_BINDING, binding.bindingId)
            putString(KEY_OWNER, binding.owner)
        }
        sent = accepted
        mutableReady.value = true
    }

    /** The binding a push or a notification tap must carry, and it must belong to [workspace], to be acted on. */
    fun matches(
        bindingId: String,
        workspace: Workspace,
    ): Boolean {
        val current = stored() ?: return false
        return current.bindingId.equals(bindingId, ignoreCase = true) && current.owner == ownerOf(workspace)
    }

    private fun stored(): PushBinding? {
        val id = prefs.getString(KEY_BINDING, null) ?: return null
        val owner = prefs.getString(KEY_OWNER, null) ?: return null
        return PushBinding(id, owner)
    }

    /**
     * A data push. Shows a notification only when it names the current binding and the alert is one this person can
     * still see unread; everything else is dropped without a trace.
     */
    suspend fun deliver(tap: AlertTap) {
        val current = stored() ?: return
        if (!current.bindingId.equals(tap.bindingId, ignoreCase = true)) return
        // A push can start the process: wait for the remembered session to settle before deciding.
        val settled = session.state.first { it != SessionState.Restoring }
        val workspace = (settled as? SessionState.Active)?.workspace ?: return
        if (!matches(tap.bindingId, workspace)) return
        val list =
            try {
                alerts.list(workspace)
            } catch (_: GarageFailure) {
                return
            } catch (_: StaleScope) {
                return
            }
        val alert = list.alerts.firstOrNull { it.id.equals(tap.alertId, ignoreCase = true) } ?: return
        mutableHints.tryEmit(Unit)
        if (alert.unread && stored() == current) notifier.show(AlertTap(current.bindingId, alert.id))
    }

    override suspend fun leaveWorkspace(workspace: Workspace) = endWorkspace(workspace.user.id)

    /**
     * Deletes, with [outgoing]'s bearer, the bindings that account left behind. Bindings of another account are left
     * for that account's own revocation, and the stored one may already belong to the next session, so it is never used.
     */
    override suspend fun revokeRemote(outgoing: Credentials) {
        val userId = outgoing.user.id
        for ((bindingId, owner) in this.outgoing.entries.toList()) {
            if (owner != userId || !this.outgoing.remove(bindingId, owner)) continue
            try {
                api.sendNoContent(Verb.Delete, PATH, outgoing.access, jsonOf(PushTokenRemoval(installationId(), bindingId)))
            } catch (_: GarageFailure) {
                // The server also drops bindings whose session family has ended.
            }
        }
    }

    override suspend fun clearAccount(userId: String) {
        endWorkspace(userId)
        tokens.forget()
        // Unregistering waits on Google Play services and the network, so Sign In never waits for it. The job is
        // recorded before this returns: the next registration joins it first, so it can never send this token again.
        synchronized(lock) {
            val previous = unregistering
            unregistering =
                scope.launch {
                    previous?.join()
                    unregister()
                }
        }
    }

    private suspend fun unregister() {
        try {
            withTimeoutOrNull(UNREGISTER_MS) { tokens.delete() }
        } catch (_: PushUnavailable) {
            // Nothing to unregister, or no network: the server binding is deleted separately.
        } catch (_: IllegalStateException) {
            // Firebase could not start; there is no token on this device to unregister.
        }
    }

    /**
     * The workspace ended: nothing registered for it may commit afterwards, its binding is forgotten (kept for
     * [userId]'s revocation when known) and its notifications are cancelled.
     */
    private fun endWorkspace(userId: String?) {
        synchronized(lock) {
            // A late sign-out signal must not wipe the binding of a session that became active meanwhile.
            if (userId == null && session.state.value !is SessionState.SignedOut) return
            ended++
            mutableReady.value = false
            sent = null
            val binding = stored()
            if (binding != null && userId != null) outgoing[binding.bindingId] = userId
            prefs.edit {
                remove(KEY_BINDING)
                remove(KEY_OWNER)
            }
        }
        notifier.cancelAll()
    }

    private fun installationId(): String =
        prefs.getString(KEY_INSTALLATION, null) ?: UUID.randomUUID().toString().also {
            prefs.edit { putString(KEY_INSTALLATION, it) }
        }

    companion object {
        val ID = Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")
        private const val PATH = "devices/push-token"
        private const val PLATFORM = "Android"
        private const val PREFS = "push"
        private const val KEY_BINDING = "binding"
        private const val KEY_INSTALLATION = "installation"
        private const val KEY_OWNER = "owner"
        private const val UNREGISTER_MS = 10_000L

        fun preferences(context: Context): SharedPreferences = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

        /**
         * A one-way key for whom the binding belongs to: account, workshop, membership and role. A re-invitation or a
         * role change is a different owner, so it never inherits an earlier binding. No id is stored in the clear.
         */
        fun ownerOf(workspace: Workspace): String {
            val key = listOf(workspace.user.id, workspace.workshop.workshopId, workspace.memberId, workspace.role.name).joinToString("/")
            val bytes = MessageDigest.getInstance("SHA-256").digest(key.toByteArray(Charsets.UTF_8))
            return bytes.joinToString("") { "%02x".format(it) }
        }
    }
}
