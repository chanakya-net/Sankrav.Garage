package com.sankrav.garage.core.money

import java.math.BigDecimal
import java.math.RoundingMode
import kotlin.math.abs

internal object MoneyMath {
    private val quantityPattern = Regex("^-?\\d{1,5}(?:\\.\\d{1,3})?$")
    private val maxQuantity = BigDecimal("99999.999")

    private val rupees = Regex("""(?:\d{1,8}|100000000)(?:\.\d{1,2})?""")
    private val grouped = Regex("""(?:\d{1,2}(?:,\d{2})*|\d{1,3}(?:,\d{3})*),\d{3}(?:\.\d{1,2})?""")
    private val lineTotal = Regex("""\d{1,13}(?:\.\d{1,2})?""")
    const val MAX_PAISE = 10_000_000_000L

    /** Accept Indian and western grouping. Nine whole digits are reserved for the exact API ceiling. */
    fun parseRupees(text: String): Long? {
        val trimmed = text.trim()
        if (',' in trimmed && !grouped.matches(trimmed)) return null
        val raw = trimmed.replace(",", "")
        if (!rupees.matches(raw)) return null
        return raw
            .toBigDecimal()
            .movePointRight(2)
            .longValueExact()
            .takeIf { it <= MAX_PAISE }
    }

    fun parseLineTotal(text: String): Long? {
        val trimmed = text.trim()
        if (',' in trimmed && !grouped.matches(trimmed)) return null
        val raw = trimmed.replace(",", "")
        if (!lineTotal.matches(raw)) return null
        return raw.toBigDecimal().movePointRight(2).longValueExact()
    }

    fun rupeesInput(paise: Long?): String =
        when {
            paise == null -> ""
            paise % 100L == 0L -> (paise / 100L).toString()
            else -> BigDecimal.valueOf(paise, 2).toPlainString()
        }

    fun parseQuantity(text: String): BigDecimal? {
        val trimmed = text.trim()
        if (!quantityPattern.matches(trimmed)) return null
        val parsed = trimmed.toBigDecimalOrNull() ?: return null
        if (parsed.abs() > maxQuantity) return null
        return normalize(parsed)
    }

    fun normalizeQuantity(text: String): String? = parseQuantity(text)?.toPlainString()

    fun lineTotalPaise(
        quantity: BigDecimal,
        unitPricePaise: Long,
    ): Long =
        quantity
            .multiply(BigDecimal.valueOf(unitPricePaise))
            .setScale(0, RoundingMode.HALF_UP)
            .longValueExact()

    fun formatRupees(paise: Long): String {
        val negative = paise < 0
        val absolute = abs(paise)
        val whole = absolute / 100
        val fraction = absolute % 100
        val grouped = groupIndian(whole.toString())
        val prefix = if (negative) "-₹" else "₹"
        return if (fraction == 0L) {
            "$prefix$grouped"
        } else {
            "$prefix$grouped.${fraction.toString().padStart(2, '0')}"
        }
    }

    private fun normalize(value: BigDecimal): BigDecimal {
        val stripped = value.stripTrailingZeros()
        return if (stripped.compareTo(BigDecimal.ZERO) == 0) {
            BigDecimal.ZERO
        } else if (stripped.scale() < 0) {
            stripped.setScale(0)
        } else {
            stripped
        }
    }

    private fun groupIndian(digits: String): String {
        if (digits.length <= 3) return digits
        val tail = digits.takeLast(3)
        val head = digits.dropLast(3)
        val builder = StringBuilder()
        var index = head.length % 2
        if (index > 0) {
            builder.append(head.substring(0, index))
        }
        while (index < head.length) {
            if (builder.isNotEmpty()) builder.append(',')
            builder.append(head.substring(index, index + 2))
            index += 2
        }
        return "$builder,$tail"
    }
}
