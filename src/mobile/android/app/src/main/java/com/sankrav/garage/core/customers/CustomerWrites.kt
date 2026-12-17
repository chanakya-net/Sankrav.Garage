package com.sankrav.garage.core.customers

import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.VehicleDto
import com.sankrav.garage.core.auth.SessionEnded
import com.sankrav.garage.core.text.ErrorText
import com.sankrav.garage.core.text.TextValue
import java.time.Instant

/**
 * The outcome of an unkeyed write (create or edit a customer or vehicle). [Unconfirmed] means the server may have
 * saved it: reload and let the person decide before anything is sent again.
 */
internal sealed interface WriteResult<out T> {
    data class Saved<T>(
        val value: T,
    ) : WriteResult<T>

    /** [retryAt] is the server's Retry-After: nothing may be sent again before it. */
    data class Rejected(
        val message: TextValue,
        val retryAt: Instant? = null,
    ) : WriteResult<Nothing>

    data object Unconfirmed : WriteResult<Nothing>
}

/** What a finished sheet reports to the screen that opened it. */
internal sealed interface CustomerResult {
    /** An existing customer chosen instead of creating another with the same phone. */
    data class Chosen(
        val customer: CustomerDto,
    ) : CustomerResult

    data class Created(
        val customer: CustomerDto,
    ) : CustomerResult

    /** [customer] already lists [vehicle]. */
    data class VehicleAdded(
        val customer: CustomerDto,
        val vehicle: VehicleDto,
    ) : CustomerResult

    data class Updated(
        val customer: CustomerDto,
    ) : CustomerResult

    /** Earlier jobs keep [from] as their customer. */
    data class VehicleMoved(
        val vehicle: VehicleDto,
        val from: CustomerDto,
        val to: CustomerDto,
    ) : CustomerResult

    /** A write finished after its sheet was closed. Lists that show customers should reload. */
    data object Changed : CustomerResult
}

private const val REQUEST_TIMEOUT = 408
private const val SERVER_ERROR = 500
private const val UNAVAILABLE = 503
private const val RATE_LIMIT_UNAVAILABLE = "RateLimit.Unavailable"

/**
 * True when the server may have committed the write: a timeout, or any 5xx except the rate limiter's own 503
 * (RateLimit.Unavailable), which refuses before anything runs.
 */
internal fun ApiFailure.mayHaveCommitted(): Boolean =
    status == REQUEST_TIMEOUT || (status >= SERVER_ERROR && !(status == UNAVAILABLE && code == RATE_LIMIT_UNAVAILABLE))

/** Runs a write and sorts its failure into rejected (safe to correct and resend) or unconfirmed. */
internal suspend fun <T> attemptWrite(block: suspend () -> T): WriteResult<T> =
    try {
        WriteResult.Saved(block())
    } catch (failure: ApiFailure) {
        if (failure.mayHaveCommitted()) WriteResult.Unconfirmed else WriteResult.Rejected(failureText(failure), failure.retryAt)
    } catch (failure: NetworkFailure) {
        if (failure.mayHaveReachedServer) WriteResult.Unconfirmed else WriteResult.Rejected(failureText(failure))
    } catch (failure: SessionEnded) {
        WriteResult.Rejected(failureText(failure))
    } catch (_: GarageFailure) {
        WriteResult.Unconfirmed
    }

/** Safe text for a failed call: allowlisted server codes, never server descriptions. */
internal fun failureText(failure: Throwable): TextValue =
    TextValue.Resource(
        when (failure) {
            is ApiFailure -> ErrorText.forFailure(failure.code, failure.status)
            is NetworkFailure -> R.string.error_network_unreachable
            is SessionEnded -> R.string.error_session_expired
            else -> R.string.error_generic
        },
    )

/** The notice shown when a save may or may not have happened. */
internal val UNCONFIRMED: TextValue = TextValue.Resource(R.string.intake_unconfirmed_save)
