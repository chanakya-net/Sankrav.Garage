package com.sankrav.garage.core.money

import java.math.BigDecimal
import java.math.RoundingMode
import kotlin.math.abs

internal object MoneyMath {
    private val quantityPattern = Regex("^-?\\d+(?:\\.\\d{1,3})?$")
    private val maxQuantity = BigDecimal("99999.999")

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
