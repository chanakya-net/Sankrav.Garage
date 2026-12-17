package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.CurrentStaffResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.HTTP_UNAUTHORIZED
import com.sankrav.garage.core.storage.StorageFailure
import java.time.Clock
import java.time.Duration

/** Cold start (SPEC 6 flow 1): finish interrupted sign-out, then rotate a remembered token once and verify identity. */
internal class SessionRestore(
    private val api: GarageApi,
    private val vault: RememberedSession,
    private val ledger: SessionLedger,
    private val cleanup: SessionCleanup,
    private val rotation: TokenRotation,
    private val clock: Clock,
) {
    /** Always publishes a final state. Callers hold the mutex and run outside any cancellable caller. */
    suspend fun run() {
        ledger.restored = true
        val unfinished = vault.logoutIncomplete()
        if (unfinished != null && !cleanup.clean(unfinished)) return
        when (val stored = vault.read()) {
            RememberedSession.Stored.None -> {
                ledger.signedOut()
            }

            RememberedSession.Stored.Pending -> {
                cleanup.clearDurableQuietly()
                ledger.signedOut(SignedOutReason.Uncertain)
            }

            is RememberedSession.Stored.Ready -> {
                resume(stored)
            }
        }
    }

    /**
     * Shows Unavailable with a retry. While credentials await verification the retry repeats only [verify]; otherwise
     * the next [run] starts again from the stored record.
     */
    fun unavailable(failure: GarageFailure? = null) {
        if (ledger.credentials == null) ledger.restored = false
        ledger.lock(LockReason.Unavailable, (failure as? ApiFailure)?.retryAt)
    }

    private suspend fun resume(stored: RememberedSession.Stored.Ready) {
        if (!stored.refreshExpiresAt.isAfter(clock.instant())) {
            cleanup.clearDurableQuietly()
            return ledger.signedOut(SignedOutReason.Expired)
        }
        try {
            vault.markPending()
        } catch (_: StorageFailure) {
            return unavailable()
        }
        val response =
            try {
                rotation.exchange(stored.refreshToken, null)
            } catch (failure: GarageFailure) {
                return failed(stored, failure)
            }
        val valid =
            SessionRules.isUsable(response, clock.instant()) && response.user.id == stored.userId &&
                response.refreshToken != stored.refreshToken && response.sessionId != stored.sessionId &&
                response.activeWorkshop?.workshopId == stored.workshopId
        if (!valid) {
            cleanup.clearDurableQuietly()
            return ledger.signedOut(SignedOutReason.Uncertain)
        }
        val next = Credentials.from(response, true, ledger.nextGeneration())
        if (!rotation.commit(next)) return
        ledger.credentials = next
        verify()
    }

    /**
     * GET auth/me with the stored successor before anything is published. Authorization failures end the session;
     * temporary ones lock as Unavailable, and [verify] runs again on retry without spending another refresh token
     * (unless the access token has expired meanwhile). The successor is already stored, so it also survives process death.
     */
    suspend fun verify() {
        ledger.unverified = true
        var current = ledger.credentials ?: return ledger.signedOut()
        if (!current.accessExpiresAt.minus(ACCESS_SKEW).isAfter(clock.instant())) {
            current =
                try {
                    rotation.rotate(current, null)
                } catch (_: SessionEnded) {
                    return
                } catch (failure: GarageFailure) {
                    return unavailable(failure)
                }
        }
        val me =
            try {
                api.get<CurrentStaffResponse>("auth/me", current.access)
            } catch (failure: ApiFailure) {
                if (failure.status in DENIED || failure.code == ACCOUNT_INACTIVE) return cleanup.end(SignedOutReason.Expired)
                return unavailable(failure)
            } catch (failure: GarageFailure) {
                return unavailable(failure)
            }
        val active = me.activeWorkshop
        val drifted =
            me.user.id != current.user.id || active?.workshopId != current.active?.workshopId ||
                active?.memberId != current.active?.memberId || (active != null && active !in me.workshops)
        if (drifted) return cleanup.end(SignedOutReason.Uncertain)
        // The verified reply is the truth for role, memberships and the person's details.
        val verified = current.copy(user = me.user, active = active, workshops = me.workshops)
        ledger.credentials = verified
        ledger.unverified = false
        ledger.publish(verified)
    }

    private suspend fun failed(
        stored: RememberedSession.Stored.Ready,
        failure: GarageFailure,
    ) {
        if (rotation.notConsumed(failure)) {
            try {
                vault.save(stored)
            } catch (_: StorageFailure) {
                return ledger.signedOut(SignedOutReason.Uncertain)
            }
            return unavailable(failure)
        }
        cleanup.clearDurableQuietly()
        ledger.signedOut(if (failure is ApiFailure) SignedOutReason.Expired else SignedOutReason.Uncertain)
    }

    private companion object {
        val ACCESS_SKEW: Duration = Duration.ofSeconds(30)
        val DENIED = setOf(401, 403)
        const val ACCOUNT_INACTIVE = "Auth.AccountInactive"
    }
}
