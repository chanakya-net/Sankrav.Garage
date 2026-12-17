package com.sankrav.garage.features.auth

import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.text.ErrorText
import com.sankrav.garage.core.text.TextValue

/** Client checks that mirror the Garage validators, so obvious mistakes never cost a rate-limited attempt. */
internal object AuthRules {
    const val EMAIL_MAX = 254
    const val NAME_MAX = 160
    const val PHONE_MAX = 32
    const val PASSWORD_MIN = 8
    const val PASSWORD_MAX = 128
    const val CODE_LENGTH = 6

    private val EMAIL = Regex("[^\\s@]+@[^\\s@]+\\.[^\\s@]+")
    private val CODE = Regex("[0-9]{$CODE_LENGTH}")

    fun email(value: String): TextValue? {
        val email = value.trim()
        return when {
            email.isEmpty() -> resource(R.string.error_field_required)
            email.length > EMAIL_MAX -> tooLong(EMAIL_MAX)
            !EMAIL.matches(email) -> resource(R.string.error_invalid_email)
            else -> null
        }
    }

    /** Sign-in checks presence only; the server decides whether the password is right. */
    fun currentPassword(value: String): TextValue? =
        when {
            value.isEmpty() -> resource(R.string.error_field_required)
            value.length > PASSWORD_MAX -> tooLong(PASSWORD_MAX)
            else -> null
        }

    fun newPassword(value: String): TextValue? =
        when {
            value.length < PASSWORD_MIN -> resource(R.string.error_password_min_length)
            value.length > PASSWORD_MAX -> tooLong(PASSWORD_MAX)
            else -> null
        }

    fun code(value: String): TextValue? = if (CODE.matches(value.trim())) null else resource(R.string.error_invalid_code)

    fun name(value: String): TextValue? =
        when {
            value.isBlank() -> resource(R.string.error_field_required)
            value.trim().length > NAME_MAX -> tooLong(NAME_MAX)
            else -> null
        }

    fun phone(value: String): TextValue? = if (value.trim().length > PHONE_MAX) tooLong(PHONE_MAX) else null

    /** A safe message for a failed call. Server descriptions are never shown. */
    fun failure(failure: Exception): TextValue =
        resource(
            when (failure) {
                is ApiFailure -> ErrorText.forFailure(failure.code, failure.status)
                is NetworkFailure -> R.string.error_network_unreachable
                else -> R.string.error_generic
            },
        )

    private fun resource(id: Int) = TextValue.Resource(id)

    private fun tooLong(max: Int) = TextValue.Resource(R.string.validation_too_long, listOf(max.toString()))
}
