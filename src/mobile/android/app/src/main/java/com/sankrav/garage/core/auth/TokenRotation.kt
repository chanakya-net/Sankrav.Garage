package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.RefreshRequest
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import java.time.Clock

/** One-use refresh token exchange (SPEC 3.2 item 3). Callers hold the coordinator's mutex. */
internal class TokenRotation(
    private val api: GarageApi,
    private val vault: RememberedSession,
    private val ledger: SessionLedger,
    private val cleanup: SessionCleanup,
    private val clock: Clock,
) {
    /**
     * Rotates [current], switching to [target] when given. Once started it always runs to completion and its result is
     * adopted, even if the caller is cancelled: abandoning it would leave a consumed token in memory, and presenting
     * that token again makes the server revoke the whole family.
     *
     * Throws [StorageFailure] or the exchange failure, credentials untouched, when nothing was consumed; otherwise
     * [SessionEnded] after local cleanup.
     */
    suspend fun rotate(
        current: Credentials,
        target: String?,
    ): Credentials =
        withContext(NonCancellable) {
            if (current.remember) vault.markPending()
            val response =
                try {
                    exchange(current.refresh, target)
                } catch (failure: GarageFailure) {
                    if (notConsumed(failure)) {
                        if (current.remember) restoreDurable(current)
                        throw failure
                    }
                    cleanup.end(if (failure is ApiFailure) SignedOutReason.Expired else SignedOutReason.Uncertain)
                    throw SessionEnded()
                }
            if (!SessionRules.isSuccessor(current, response, target, clock.instant())) {
                cleanup.end(SignedOutReason.Uncertain)
                throw SessionEnded()
            }
            val next = Credentials.from(response, current.remember, ledger.nextGeneration())
            // SPEC 3.2.3: a remembered successor is committed before any access is published, or not used at all.
            if (next.remember && !commit(next)) throw SessionEnded()
            ledger.credentials = next
            next
        }

    suspend fun exchange(
        refreshToken: String,
        workshopId: String?,
    ): AuthSessionResponse {
        val payload = garageJson.encodeToJsonElement(RefreshRequest.serializer(), RefreshRequest(refreshToken, workshopId))
        return api.send<AuthSessionResponse>(Verb.Post, "auth/refresh", null, payload).value
    }

    /** True when the server certainly never processed the token: no connection, or a rate-limit refusal. */
    fun notConsumed(failure: GarageFailure) =
        (failure is NetworkFailure && !failure.mayHaveReachedServer) ||
            (failure is ApiFailure && (failure.status in UNSERVED || failure.code == "second-factor-needed"))

    /**
     * Stores a remembered successor. On failure the local credentials are cleared, the successor is revoked on a best
     * effort basis and Sign In explains why; the caller must not use it.
     */
    suspend fun commit(next: Credentials): Boolean =
        try {
            vault.commit(next)
            true
        } catch (_: StorageFailure) {
            cleanup.end(SignedOutReason.NotSaved)
            cleanup.revokeLater(next)
            false
        }

    private suspend fun restoreDurable(current: Credentials) {
        try {
            vault.commit(current)
        } catch (_: StorageFailure) {
            // The marker remains, so the next launch asks for sign-in instead of presenting a stale token.
        }
    }

    private companion object {
        val UNSERVED = setOf(429, 503)
    }
}
