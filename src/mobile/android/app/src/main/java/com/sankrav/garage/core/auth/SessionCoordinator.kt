package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.CurrentStaffResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.HTTP_UNAUTHORIZED
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.storage.SecretStore
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.time.Clock
import java.time.Duration
import java.time.Instant
import java.util.concurrent.atomic.AtomicReference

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
    private val api: GarageApi,
    private val store: SecretStore,
    private val background: CoroutineScope,
    private val clock: Clock = Clock.systemUTC(),
    scheduleSignOut: () -> Unit = {},
) {
    private val mutex = Mutex()
    private val ledger = SessionLedger()
    private val vault = RememberedSession(store)
    val signOuts = SignOutQueue(api, store, scheduleSignOut)
    val pendingLogout: StateFlow<Boolean> = signOuts.pending
    val paused = MutableStateFlow<Instant?>(null)
    private val continuation = AtomicReference<OwnerAction?>(null)
    val ownerVerified get() = ledger.credentials?.ownerVerified == true
    val userId get() = ledger.credentials?.user?.id

    fun takeOwnerAction(): OwnerAction? = continuation.getAndSet(null)?.takeIf { ownerVerified && it.userId == userId }

    fun ownerSelection(
        id: String,
        refused: Boolean = false,
    ): OwnerAction? {
        val current = ledger.credentials ?: return null
        val target = current.workshops.firstOrNull { it.workshopId == id } ?: return null
        if (!refused && (target.role != WorkshopRole.Owner || current.ownerVerified)) return null
        return OwnerAction(current.user.id, workshopId = id, memberId = target.memberId)
    }

    val loginId get() = ledger.credentials?.let { it.familyId ?: it.sessionId }
    private val cleanup = SessionCleanup(api, vault, ledger, background, signOuts)
    private val rotation = TokenRotation(api, vault, ledger, cleanup, clock)
    private val restoration = SessionRestore(api, vault, ledger, cleanup, rotation, clock)
    val state: StateFlow<SessionState> = ledger.state

    /** Whether the current session is kept across process death. */
    val remembered: Boolean
        get() = ledger.credentials?.remember == true

    /** Registers local cleanup before [restore] runs. */
    fun register(participant: SessionParticipant) = cleanup.register(participant)

    /** The destructive switch requires explicit confirmation while signed out. Block reuse until cleanup succeeds. */
    suspend fun enableSharedPhone() =
        detached {
            mutex.withLock {
                if (ledger.credentials != null || ledger.cleanupUser != null) throw StorageFailure()
                store.write(AuthRepository.SHARED, "true")
                if (!cleanup.clean(RememberedSession.UNKNOWN_ACCOUNT)) throw StorageFailure()
            }
        }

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
                    LockReason.LogoutIncomplete -> ledger.cleanupUser?.let { cleanup.retry(it) } ?: ledger.signedOut()
                    LockReason.Unavailable -> if (ledger.unverified && ledger.credentials != null) verifyGuarded() else restoreGuarded()
                    LockReason.Switching, LockReason.SigningOut -> Unit
                }
            }
        }

    /**
     * Installs a session from sign-in or workshop creation. Waits for
     * outstanding cleanup. Throws [StorageFailure] when a remembered token cannot be committed.
     */
    suspend fun install(
        response: AuthSessionResponse,
        remember: Boolean,
        expectedEpoch: Long? = null,
        expectedLogin: String? = null,
        ownerAction: OwnerAction? = null,
    ) = detached {
        mutex.withLock {
            ensureCurrent(expectedEpoch, expectedLogin)
            ledger.cleanupUser?.let { if (!cleanup.clean(it)) throw StorageFailure() }
            if (!SessionRules.isUsable(response, clock.instant())) throw ProtocolFailure()
            val previous = ledger.credentials
            val leaving = ledger.workspace
            prepareLogin(previous, response.user.id)
            val next = Credentials.from(response, remember, ledger.nextGeneration())
            try {
                if (remember) vault.commit(next) else vault.clear()
            } catch (failure: StorageFailure) {
                cleanup.revokeLater(next)
                throw failure
            }
            paused.value = null
            if (expectedLogin != null) signOuts.loggedIn()
            ledger.credentials = next
            ledger.unverified = false
            ledger.restored = true
            leaving?.let { cleanup.leave(it) }
            continuation.set(ownerAction)
            if (expectedEpoch == null || ledger.epoch == expectedEpoch) ledger.publish(next)
            if (previous != null && previous.sessionId != next.sessionId) cleanup.removeBindingsLater(previous)
        }
    }

    private suspend fun prepareLogin(
        previous: Credentials?,
        user: String,
    ) {
        if (previous == null) {
            cleanup.prepareSharedLogin()
        } else if (previous.user.id != user && !cleanup.clean(previous.user.id)) {
            throw StorageFailure()
        }
    }

    private fun ensureCurrent(
        epoch: Long?,
        expectedLogin: String?,
    ) {
        epoch?.let(ledger::ensure)
        if (expectedLogin != null && expectedLogin != loginId.orEmpty()) throw StaleScope()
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
                        pauseIfNeeded(failure)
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
            abandoned?.let(cleanup::removeBindingsLater)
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
                    continuation.set(null)
                    paused.value = null
                    ledger.credentials = null
                    ledger.unverified = false
                    ledger.generation++
                    leaving?.let { cleanup.leave(it) }
                    val userId = current?.user?.id ?: ledger.cleanupUser
                    if (userId == null) ledger.signedOut() else cleanup.clean(userId, current?.signOutToken)
                    current
                }
            outgoing?.let { cleanup.revokeLater(it, queued = true) }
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

    private suspend fun <T> call(
        epoch: Long,
        replay: Boolean,
        block: suspend (String) -> T,
    ): T =
        try {
            authorized(epoch, replay, block)
        } catch (failure: ApiFailure) {
            if (ledger.epoch == epoch) pauseIfNeeded(failure)
            throw failure
        }

    private fun pauseIfNeeded(failure: GarageFailure) {
        if (failure is ApiFailure && failure.status == UNAVAILABLE && (failure.code == null || failure.code == "Identity.Unavailable")) {
            paused.value = failure.retryAt ?: clock.instant().plusSeconds(RETRY_SECONDS)
        }
    }

    /** Probe a read only. Never replay a write after a pause. */
    suspend fun resume() {
        val epoch = ledger.epoch
        val deadline = paused.value ?: return
        if (deadline.isAfter(clock.instant())) return
        try {
            read(epoch) { api.get<CurrentStaffResponse>("auth/me", it) }
            paused.compareAndSet(deadline, null)
        } catch (_: GarageFailure) {
            val retry = if (ledger.credentials == null) null else clock.instant().plusSeconds(RETRY_SECONDS)
            paused.compareAndSet(deadline, retry)
        }
    }

    private suspend fun <T> authorized(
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
            signOuts.recover()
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
        const val UNAVAILABLE = 503
        const val RETRY_SECONDS = 10L
        val EXPIRY_SKEW: Duration = Duration.ofSeconds(30)
    }
}
