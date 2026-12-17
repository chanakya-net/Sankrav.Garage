package com.sankrav.garage.core.text

/** Digit grouping used across the nine Indian locales: 74,444 and 7,44,444. ASCII digits, like MoneyMath. */
internal object IndianNumber {
    private const val TAIL = 3
    private const val PAIR = 2
    private val integer = Regex("^-?\\d+$")

    /** Groups a whole number; anything else (decimals, text) is returned unchanged. */
    fun group(raw: String): String {
        val text = raw.trim()
        if (!integer.matches(text)) return raw
        val negative = text.startsWith("-")
        val grouped = groupDigits(text.removePrefix("-").trimStart('0').ifEmpty { "0" })
        return if (negative) "-$grouped" else grouped
    }

    fun group(value: Long): String = group(value.toString())

    private fun groupDigits(digits: String): String {
        if (digits.length <= TAIL) return digits
        val head =
            digits
                .dropLast(TAIL)
                .reversed()
                .chunked(PAIR)
                .joinToString(",")
                .reversed()
        return head + "," + digits.takeLast(TAIL)
    }
}
