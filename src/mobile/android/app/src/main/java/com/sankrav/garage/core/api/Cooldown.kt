package com.sankrav.garage.core.api

import kotlinx.coroutines.delay
import java.time.Duration
import java.time.Instant

/** The server's Retry-After for [failure], if it sent one (SPEC 7.3). */
internal fun retryAtOf(failure: Throwable): Instant? = (failure as? ApiFailure)?.retryAt

/** True while [retryAt] has not passed. */
internal fun coolingDown(retryAt: Instant?): Boolean = retryAt?.isAfter(Instant.now()) == true

/** Suspends until [retryAt] has passed, so a request is never sent inside a server cooldown. */
internal suspend fun waitFor(retryAt: Instant?) {
    val left = retryAt?.let { Duration.between(Instant.now(), it).toMillis() } ?: return
    if (left > 0) delay(left)
}
