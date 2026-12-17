package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.HTTP_UNAUTHORIZED
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.storage.SecretStore
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.time.Clock
import java.time.Duration

/**
 * Owns credentials, rotation and workspace epochs (SPEC 3.2). One mutex serializes refresh, restore, install,
 * switch and sign-out. The access token lives only in memory. A remembered refresh token is replaced by a pending
 * marker before it is presented and the validated successor is committed before access is published.
 *
 * Restore, install, switch, sign-out and retry run in [background] and always end in a published state, even when
 * the caller (a ViewModel) is cancelled; the caller only stops waiting. Every failure a caller sees is a
 * [GarageFailure] or a [StaleScope] cancellation.
 */
internal class SessionCoordinator(
    api: GarageApi,
    store: SecretStore,
    private val background: CoroutineScope,
    private val clock: Clock = Clock.systemUTC(),
) {
    private val mutex = Mutex()
    private val ledger = SessionLedger()
    private val vault = RememberedSession(store)
    private val cleanup = SessionCleanup(api, vault, ledger, background)
    private val rotation = TokenRotation(api, vault, ledger, cleanup, clock)
    private val restoration = SessionRestore(api, vault, ledger, cleanup, rotation, clock)
    val state: StateFlow<SessionState> = ledger.state

    /** Whether the current session is kept across process death. */
    val remembered: Boolean
        get() = ledger.credentials?.remember == true

    /** Registers local cleanup before [restore] runs. */
    fun register(participant: SessionParticipant) = cleanup.register(participant)

    /** Startup: finish interrupted sign-out cleanup, then resume a remembered session once. */
    suspend fun restore() =
        detached {
            mutex.withLock {
                if (!ledger.restored && ledger.credentials == null) restoreGuarded()
            }
        }

    /** Retries cleanup after [LockReason.LogoutIncomplete] or restore after [LockReason.Unavailable]. */
    suspend fun retry() =
        detached {
            mutex.withLock {
                val locked = ledger.state.value as? SessionState.Locked ?: return@withLock
                when (locked.reason) {
                    LockReason.LogoutIncomplete -> ledger.cleanupUser?.let { cleanup.clean(it) } ?: ledger.signedOut()
                    LockReason.Unavailable -> if (ledger.unverified && ledger.credentials != null) verifyGuarded() else restoreGuarded()
                    LockReason.Switching, LockReason.SigningOut -> Unit
                }
            }
        }

    /**
     * Installs a session from sign-in, verification, invitation acceptance or workshop creation. Waits for
     * outstanding cleanup. Throws [StorageFailure] when a remembered token cannot be committed.
     */
    suspend fun install(
        response: AuthSessionResponse,
        remember: Boolean,
        expectedEpoch: Long? = null,
    ) = detached {
        val replaced =
            mutex.withLock {
                expectedEpoch?.let(ledger::ensure)
                ledger.cleanupUser?.let { if (!cleanup.clean(it)) throw StorageFailure() }
                if (!SessionRules.isUsable(response, clock.instant())) throw ProtocolFailure()
                val previous = ledger.credentials
                val leaving = ledger.workspace
                if (previous != null && previous.user.id != response.user.id && !cleanup.clean(previous.user.id)) {
                    throw StorageFailure()
                }
                val next = Credentials.from(response, remember, ledger.nextGeneration())
                try {
                    if (remember) vault.commit(next) else vault.clear()
                } catch (failure: StorageFailure) {
                    cleanup.revokeLater(next)
                    throw failure
                }
                ledger.credentials = next
                ledger.unverified = false
                ledger.restored = true
                leaving?.let { cleanup.leave(it) }
                if (expectedEpoch == null || ledger.epoch == expectedEpoch) ledger.publish(next)
                previous?.takeIf { it.sessionId != next.sessionId }
            }
        replaced?.let(cleanup::revokeLater)
    }

    /**
     * Activates a membership through POST auth/refresh with workshopId. Denied or uncertain switches sign out.
     * A switch the server never processed resumes the previous workspace and rethrows the failure.
     */
    suspend fun selectWorkshop(workshopId: String) =
        detached {
            val leaving = ledger.workspace
            ledger.lock(LockReason.Switching)
            val switching = ledger.epoch
            var unserved: GarageFailure? = null
            val abandoned =
                mutex.withLock {
                    leaving?.let { cleanup.leave(it) }
                    val current = ledger.credentials ?: return@withLock null.also { ledger.signedOut() }
                    try {
                        val next = rotation.rotate(current, workshopId)
                        // A sign-out that started meanwhile owns the state; never reopen a workspace behind it.
                        if (ledger.epoch == switching) ledger.publish(next)
                        null
                    } catch (failure: GarageFailure) {
                        if (ledger.credentials === current) {
                            unserved = failure
                            if (ledger.epoch == switching) ledger.publish(current)
                            null
                        } else {
                            // Keep the more specific reason when the successor could not be stored.
                            val stored = (ledger.state.value as? SessionState.SignedOut)?.reason == SignedOutReason.NotSaved
                            if (!stored) cleanup.end(SignedOutReason.SwitchDenied)
                            current
                        }
                    }
                }
            abandoned?.let(cleanup::revokeLater)
            unserved?.let { throw it }
        }

    suspend fun pendingWork(): PendingWork {
        val userId = ledger.credentials?.user?.id ?: return PendingWork()
        return cleanup.pendingWork(userId)
    }

    /**
     * Locks at once and advances the epoch, then clears credentials and local account data under the mutex. Sign In
     * shows before any network call. Revocation runs afterwards with the outgoing credentials only.
     */
    suspend fun signOut(onLocked: () -> Unit = {}) {
        val leaving = ledger.workspace
        ledger.lock(LockReason.SigningOut)
        try {
            onLocked()
        } finally {
            finishSignOut(leaving)
        }
    }

    private suspend fun finishSignOut(leaving: Workspace?) {
        detached {
            val outgoing =
                mutex.withLock {
                    val current = ledger.credentials
                    ledger.credentials = null
                    ledger.unverified = false
                    ledger.generation++
                    leaving?.let { cleanup.leave(it) }
                    val userId = current?.user?.id ?: ledger.cleanupUser
                    if (userId == null) ledger.signedOut() else cleanup.clean(userId)
                    current
                }
            outgoing?.let(cleanup::revokeLater)
        }
    }

    /** An authorized read. One 401 triggers a coalesced refresh and a single retry. */
    suspend fun <T> read(
        epoch: Long,
        block: suspend (token: String) -> T,
    ): T = call(epoch, replay = true, block)

    /** An authorized command. A 401 refreshes credentials for later calls but the command is never replayed. */
    suspend fun <T> write(
        epoch: Long,
        block: suspend (token: String) -> T,
    ): T = call(epoch, replay = false, block)

    /** Only the durable note/photo outbox may repeat a keyed send after a verified refresh. The callback
     * rechecks job access, server reconciliation and the original claim for each attempt.
     */
    suspend fun <T> sendEvidence(
        epoch: Long,
        block: suspend (token: String) -> T,
    ): T = call(epoch, replay = true, block)

    /** For calls valid with or without a session, such as accepting an invitation. */
    suspend fun <T> optionalWrite(block: suspend (token: String?) -> T): T =
        if (ledger.credentials == null) block(null) else write(ledger.epoch) { block(it) }

    private suspend fun <T> call(
        epoch: Long,
        replay: Boolean,
        block: suspend (String) -> T,
    ): T {
        val first = usable(epoch)
        val result =
            try {
                block(first.access)
            } catch (failure: ApiFailure) {
                if (failure.status != HTTP_UNAUTHORIZED) throw failure
                val renewed = refreshAfter(first.generation, epoch)
                if (!replay || failure.retryAt?.isAfter(clock.instant()) == true) throw failure
                ledger.ensure(epoch)
                block(renewed.access)
            }
        ledger.ensure(epoch)
        return result
    }

    private suspend fun usable(epoch: Long): Credentials {
        ledger.ensure(epoch)
        val current = ledger.credentials ?: throw SessionEnded()
        val fresh = current.accessExpiresAt.minus(EXPIRY_SKEW).isAfter(clock.instant())
        return if (fresh) current else refreshAfter(current.generation, epoch)
    }

    /** Coalesces refreshes: a caller holding an older generation reuses the rotation another caller completed. */
    private suspend fun refreshAfter(
        stale: Long,
        epoch: Long,
    ): Credentials =
        mutex.withLock {
            ledger.ensure(epoch)
            val current = ledger.credentials ?: throw SessionEnded()
            if (current.generation != stale) return@withLock current
            val next = rotation.rotate(current, null)
            val workspace = ledger.workspace
            if (ledger.epoch == epoch && workspace != null && workspace.role != next.active?.role) {
                // Apply role changes before anything renders: old results carry the old epoch and are dropped.
                cleanup.leave(workspace)
                ledger.publish(next)
            }
            next
        }

    /** A restore that fails unexpectedly still leaves a state with a retry rather than Restoring forever. */
    private suspend fun restoreGuarded() {
        try {
            restoration.run()
        } catch (cancelled: CancellationException) {
            restoration.unavailable()
            throw cancelled
        } catch (failure: GarageFailure) {
            restoration.unavailable(failure)
        } catch (_: RuntimeException) {
            restoration.unavailable()
        }
    }

    private suspend fun verifyGuarded() {
        try {
            restoration.verify()
        } catch (cancelled: CancellationException) {
            restoration.unavailable()
            throw cancelled
        } catch (_: RuntimeException) {
            restoration.unavailable()
        }
    }

    /** Runs [block] in the coordinator's own scope; cancelling the caller never abandons it halfway. */
    private suspend fun <T> detached(block: suspend () -> T): T = background.async { block() }.await()

    private companion object {
        val EXPIRY_SKEW: Duration = Duration.ofSeconds(30)
    }
}
