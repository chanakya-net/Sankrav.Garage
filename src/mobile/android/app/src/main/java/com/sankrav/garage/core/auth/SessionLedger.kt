package com.sankrav.garage.core.auth

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.time.Instant
import java.util.concurrent.atomic.AtomicLong

/**
 * The in-memory session record shared by the coordinator's parts: the published state, the workspace epoch and the
 * live credentials. Fields other than [credentials] change only while the coordinator's mutex is held.
 */
internal class SessionLedger {
    private val epochs = AtomicLong()
    private val mutable = MutableStateFlow<SessionState>(SessionState.Restoring)
    val state: StateFlow<SessionState> = mutable.asStateFlow()

    @Volatile
    var credentials: Credentials? = null
    var generation = 0L
    var cleanupUser: String? = null
    var restored = false

    /** Credentials were rotated on restore but GET auth/me has not yet confirmed them; nothing is published. */
    var unverified = false

    val epoch: Long
        get() = epochs.get()

    val workspace: Workspace?
        get() = (mutable.value as? SessionState.Active)?.workspace

    fun nextGeneration() = ++generation

    fun ensure(epoch: Long) {
        if (epochs.get() != epoch) throw StaleScope()
    }

    /** Closes the current workspace at once: every result started under the old epoch is dropped. */
    fun lock(
        reason: LockReason,
        retryAt: Instant? = null,
    ) {
        epochs.incrementAndGet()
        mutable.value = SessionState.Locked(reason, retryAt)
    }

    /** Shows a lock without a new epoch, while the mutex already excludes every other change. */
    fun show(locked: SessionState.Locked) {
        mutable.value = locked
    }

    fun signedOut(reason: SignedOutReason = SignedOutReason.None) {
        epochs.incrementAndGet()
        mutable.value = SessionState.SignedOut(reason)
    }

    fun publish(current: Credentials) {
        val epoch = epochs.incrementAndGet()
        val account = Account(current.user, current.workshops)
        val active = current.active
        mutable.value =
            when {
                active != null -> SessionState.Active(Workspace(account, active, epoch))
                current.workshops.isEmpty() -> SessionState.NeedsWorkshopSetup(account, epoch)
                else -> SessionState.NeedsWorkshopSelection(account, epoch)
            }
    }
}
