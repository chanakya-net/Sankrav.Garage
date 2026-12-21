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
    private val signOuts: SignOutQueue,
) {
    private var queuedToken: String? = null
    private val participants = CopyOnWriteArrayList<SessionParticipant>()

    fun register(participant: SessionParticipant) {
        participants += participant
    }

    suspend fun prepareSharedLogin() {
        if (!vault.shared()) return
        for (participant in participants) participant.prepareSharedLogin()
    }

    suspend fun retry(userId: String) {
        if (clean(userId)) signOuts.recover()
    }

    suspend fun pendingWork(userId: String): PendingWork =
        participants.fold(PendingWork()) { total, participant -> total + participant.pendingWork(userId) }

    /**
     * Durably removes credentials and the account's local data. Returns false and stays locked on failure. Sign In
     * shows as soon as this returns, so participants clear local state here and leave anything that waits on the
     * network (push unregistration, server deletes) to background work or [SessionParticipant.revokeRemote].
     */
    suspend fun clean(
        userId: String,
        token: String? = null,
    ): Boolean {
        if (token != null) queuedToken = token
        ledger.cleanupUser = userId
        ledger.show(SessionState.Locked(LockReason.SigningOut))
        var complete = succeeds { vault.markLogout(userId) }
        queuedToken?.let {
            complete = succeeds { signOuts.enqueue(it) } && complete
        }
        complete = succeeds { vault.clear() } && complete
        for (participant in participants) complete = succeeds { participant.clearAccount(userId) } && complete
        if (complete) complete = succeeds { vault.clearLogout() }
        if (complete) {
            queuedToken = null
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
        val current = ledger.credentials
        ledger.credentials = null
        ledger.unverified = false
        ledger.generation++
        // Scheduled background work belongs to the ended session. Signing in again reschedules pending items.
        leaving?.let { leave(it) }
        if (current != null && !current.remember && vault.shared()) {
            if (!clean(current.user.id)) return
        } else {
            clearDurableQuietly()
        }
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

    /** Replacing a local session must drop its push bindings without terminating the shared central session. */
    fun removeBindingsLater(outgoing: Credentials) {
        background.launch {
            for (participant in participants) succeeds { participant.revokeRemote(outgoing) }
        }
    }

    fun revokeLater(
        outgoing: Credentials,
        queued: Boolean = false,
    ) {
        background.launch { revoke(outgoing, queued) }
    }

    /** Best effort: participants first (push deletion), then revoke with the outgoing bearer and refresh token. */
    private suspend fun revoke(
        outgoing: Credentials,
        queued: Boolean,
    ) {
        for (participant in participants) succeeds { participant.revokeRemote(outgoing) }
        if (outgoing.signOutToken != null) {
            succeeds {
                if (!queued) signOuts.enqueue(outgoing.signOutToken)
                signOuts.send()
            }
            return
        }
        succeeds {
            val payload = garageJson.encodeToJsonElement(SignOutRequest.serializer(), SignOutRequest(outgoing.refresh))
            api.send<SignOutReceipt>(Verb.Post, "auth/sign-out", outgoing.access, payload)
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
