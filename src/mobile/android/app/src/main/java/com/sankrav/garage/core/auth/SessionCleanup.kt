package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.SignOutRequest
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.garageJson
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import java.util.concurrent.CopyOnWriteArrayList

/** Local and remote cleanup: participants, durable credential removal and best-effort revocation. */
internal class SessionCleanup(
    private val api: GarageApi,
    private val vault: RememberedSession,
    private val ledger: SessionLedger,
    private val background: CoroutineScope,
) {
    private val participants = CopyOnWriteArrayList<SessionParticipant>()

    fun register(participant: SessionParticipant) {
        participants += participant
    }

    suspend fun pendingWork(userId: String): PendingWork =
        participants.fold(PendingWork()) { total, participant -> total + participant.pendingWork(userId) }

    /**
     * Durably removes credentials and the account's local data. Returns false and stays locked on failure. Sign In
     * shows as soon as this returns, so participants clear local state here and leave anything that waits on the
     * network (push unregistration, server deletes) to background work or [SessionParticipant.revokeRemote].
     */
    suspend fun clean(userId: String): Boolean {
        ledger.cleanupUser = userId
        ledger.show(SessionState.Locked(LockReason.SigningOut))
        var complete = succeeds { vault.markLogout(userId) }
        complete = succeeds { vault.clear() } && complete
        for (participant in participants) complete = succeeds { participant.clearAccount(userId) } && complete
        if (complete) complete = succeeds { vault.clearLogout() }
        if (complete) {
            ledger.cleanupUser = null
            ledger.signedOut()
        } else {
            ledger.show(SessionState.Locked(LockReason.LogoutIncomplete))
        }
        return complete
    }

    /** Ends the session locally: memory, then the durable record, then Sign In. */
    suspend fun end(reason: SignedOutReason) {
        val leaving = ledger.workspace
        ledger.credentials = null
        ledger.unverified = false
        ledger.generation++
        // Scheduled background work belongs to the ended session. Signing in again reschedules pending items.
        leaving?.let { leave(it) }
        clearDurableQuietly()
        ledger.signedOut(reason)
    }

    suspend fun leave(workspace: Workspace) {
        // Leaving only drops caches and views; durable cleanup is verified at sign-out.
        for (participant in participants) succeeds { participant.leaveWorkspace(workspace) }
    }

    suspend fun clearDurableQuietly() {
        // A remaining marker or token is unusable without a fresh rotation and is cleared at next sign-in.
        succeeds { vault.clear() }
    }

    fun revokeLater(outgoing: Credentials) {
        background.launch { revoke(outgoing) }
    }

    /** Best effort: participants first (push deletion), then revoke with the outgoing bearer and refresh token. */
    private suspend fun revoke(outgoing: Credentials) {
        for (participant in participants) succeeds { participant.revokeRemote(outgoing) }
        succeeds {
            val payload = garageJson.encodeToJsonElement(SignOutRequest.serializer(), SignOutRequest(outgoing.refresh))
            api.sendNoContent(Verb.Post, "auth/sign-out", outgoing.access, payload)
        }
    }

    /** Runs one cleanup step. A failing step, expected or not, is reported as false so the next step still runs. */
    private suspend fun succeeds(step: suspend () -> Unit): Boolean =
        try {
            step()
            true
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: GarageFailure) {
            false
        } catch (_: RuntimeException) {
            false
        }
}
