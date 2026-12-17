package com.sankrav.garage.core.outbox

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.HTTP_UNAUTHORIZED
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.storage.StorageFailure
import java.io.InterruptedIOException

private val BACKOFF_MS = longArrayOf(10_000, 30_000, 120_000, 600_000)

/** Concurrency.Conflict: a 409 for database lock contention (evidence raced a job write). Sending again is safe. */
private val TRANSIENT_CODES =
    setOf("Photo.BodyIncomplete", "Photo.StorageUnavailable", "RateLimit.Unavailable", "Concurrency.Conflict")
private val TRANSIENT_HTTP = setOf(HTTP_UNAUTHORIZED, 408, 425, 429)

internal fun ApiFailure.accessLost() = status == 403 || status == 404 || code == "Job.NotFound"

internal fun OutboxItem.afterFailure(
    failure: GarageFailure,
    now: Long,
): OutboxItem {
    val http = failure as? ApiFailure
    val waitingForAuth = http?.status == HTTP_UNAUTHORIZED && http.retryAt == null
    val retry =
        failure is NetworkFailure || failure is StorageFailure ||
            (http != null && (http.status in TRANSIENT_HTTP || http.status in 500..599 || http.code in TRANSIENT_CODES))
    val backoff = BACKOFF_MS[attemptCount.coerceAtMost(BACKOFF_MS.lastIndex)]
    val server = http?.retryAt?.toEpochMilli()
    return copy(
        state =
            when {
                waitingForAuth -> OutboxState.BLOCKED
                retry -> OutboxState.WAITING
                else -> OutboxState.FAILED
            },
        claimId = null,
        leaseUntilEpochMs = null,
        errorCode = http?.code,
        attemptCount = attemptCount + 1,
        serverRetryAtEpochMs = server,
        nextRetryAtEpochMs = if (retry && !waitingForAuth) maxOf(now + backoff, server ?: 0) else server,
    )
}

/** Keep concurrency conservative after any timeout, even across successive drains in the same process. */
internal class UploadWidth {
    private var needed = 0

    fun limit(
        metered: Boolean,
        upstreamKbps: Int,
    ): Int =
        when {
            needed > 0 || metered || upstreamKbps in 1 until SLOW_KBPS -> 1
            upstreamKbps >= FAST_KBPS -> 3
            else -> 2
        }

    fun record(failure: GarageFailure?) {
        if (failure?.cause is InterruptedIOException || (failure as? ApiFailure)?.status == 408) {
            needed = 3
        } else if (failure == null && needed > 0) {
            needed--
        }
    }

    private companion object {
        const val SLOW_KBPS = 1_000
        const val FAST_KBPS = 10_000
    }
}
