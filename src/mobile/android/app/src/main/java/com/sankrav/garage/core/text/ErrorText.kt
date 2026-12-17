package com.sankrav.garage.core.text

import androidx.annotation.StringRes
import com.sankrav.garage.R

/**
 * Maps server problem codes to compiled strings. Only codes in the generated allowlist ([ErrorCodeResources]) are
 * shown; anything else, and every server description, falls back to a generic message.
 */
internal object ErrorText {
    private const val UNAUTHORIZED = 401
    private const val FORBIDDEN = 403
    private const val CONFLICT = 409
    private const val TOO_MANY_REQUESTS = 429
    private const val BAD_REQUEST = 400
    private const val UNPROCESSABLE = 422
    private const val SERVICE_UNAVAILABLE = 503

    @StringRes
    fun forCode(code: String?): Int = ErrorCodeResources.byCode[code] ?: R.string.error_generic

    /** A failed call: unreachable network first, then the allowlisted code, then the HTTP status. */
    @StringRes
    fun forFailure(
        code: String?,
        httpStatus: Int?,
        networkUnreachable: Boolean = false,
    ): Int =
        when {
            networkUnreachable -> R.string.error_network_unreachable
            ErrorCodeResources.byCode.containsKey(code) -> forCode(code)
            else -> forStatus(httpStatus)
        }

    /** A safe field-level message from a validation field name such as Email or Intake.OdometerKm. */
    @StringRes
    fun forField(field: String?): Int =
        when (field?.substringAfterLast('.')?.substringBefore('[')?.lowercase()) {
            "email" -> R.string.error_invalid_email
            "code" -> R.string.error_invalid_code
            "newpassword" -> R.string.error_password_min_length
            else -> R.string.error_field_invalid
        }

    @StringRes
    private fun forStatus(httpStatus: Int?): Int =
        when (httpStatus) {
            UNAUTHORIZED -> R.string.error_session_expired
            FORBIDDEN -> R.string.error_auth_forbidden
            CONFLICT -> R.string.error_concurrency_conflict
            TOO_MANY_REQUESTS -> R.string.error_rate_limit_exceeded
            SERVICE_UNAVAILABLE -> R.string.error_rate_limit_unavailable
            BAD_REQUEST, UNPROCESSABLE -> R.string.error_validation_failed
            else -> R.string.error_generic
        }
}
