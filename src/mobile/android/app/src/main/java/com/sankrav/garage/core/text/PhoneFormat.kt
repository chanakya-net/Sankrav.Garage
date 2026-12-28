package com.sankrav.garage.core.text

/** Phone number helpers for Indian numbers. Server and search forms are digits only. */
internal object PhoneFormat {
    private const val NATIONAL_LENGTH = 10
    private const val INTERNATIONAL_LENGTH = 12
    private const val GROUP = 5
    private const val COUNTRY_CODE = "91"

    fun digits(raw: String?): String = raw.orEmpty().filter { it in '0'..'9' }

    /** A visual cue only. A pasted international number must never appear to have two prefixes. */
    fun showIndiaPrefix(raw: String): Boolean {
        val digits = digits(raw)
        return digits.length <= NATIONAL_LENGTH && (digits.isEmpty() || digits.first() in '6'..'9') &&
            raw.all { it in '0'..'9' || it in " -()" }
    }

    /** The form the server saves: ten digits of an Indian mobile get +91, anything else is kept as typed. */
    fun saved(raw: String): String {
        val typed = raw.trim()
        val digits = digits(typed)
        val mobile = digits.length == NATIONAL_LENGTH && digits.first() in '6'..'9'
        return if (mobile && typed.all { it in '0'..'9' || it in " -()" }) "+$COUNTRY_CODE " + split(digits) else typed
    }

    /** Last ten digits, the form used to find customers who share a phone. */
    fun lastTenDigits(raw: String?): String = digits(raw).takeLast(NATIONAL_LENGTH)

    fun isSameNumber(
        first: String?,
        second: String?,
    ): Boolean {
        val left = lastTenDigits(first)
        return left.isNotEmpty() && left == lastTenDigits(second)
    }

    /** 9876543210 reads 98765 43210 and +919876543210 reads +91 98765 43210; other shapes are kept as typed. */
    fun group(raw: String?): String {
        val typed = raw.orEmpty().trim()
        val digits = digits(typed)
        return when {
            digits.length == NATIONAL_LENGTH && !typed.startsWith("+") -> {
                split(digits)
            }

            digits.length == INTERNATIONAL_LENGTH && digits.startsWith(COUNTRY_CODE) -> {
                "+$COUNTRY_CODE " + split(digits.drop(COUNTRY_CODE.length))
            }

            else -> {
                typed
            }
        }
    }

    /** What the dialer needs: digits with an optional leading plus, or null when there are no digits. */
    fun dialNumber(raw: String?): String? {
        val digits = digits(raw)
        val plus = if (raw.orEmpty().trim().startsWith("+")) "+" else ""
        return digits.takeIf { it.isNotEmpty() }?.let { plus + it }
    }

    private fun split(national: String): String = national.take(GROUP) + " " + national.drop(GROUP)
}
